using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;

namespace Nankora.Gateway;

public record AdminOpenSession(string Id, bool Current, string Browser, string Os, bool Mobile, string Ip,
    DateTimeOffset Started, DateTimeOffset LastAccess);

public record AdminFactor(string Id, string Type, string? Label, DateTimeOffset Created, int? Remaining, int? Total);

/// <summary><c>Attempts</c> é quantas recusas seguidas, do mesmo endereço, viraram uma linha.</summary>
public record AdminSignIn(DateTimeOffset At, bool Refused, string? Method, string Ip, int Attempts);

public record AdminSecurityView(IReadOnlyList<AdminOpenSession> Sessions, IReadOnlyList<AdminFactor> Factors,
    IReadOnlyList<AdminSignIn>? SignIns);

/// <summary>
/// A tela de Segurança (quadro F11), com o token da própria pessoa: sessões e segundo fator pela Account API do
/// Keycloak. Criar, trocar e remover fator são ações do próprio Keycloak (<see cref="Action"/>), que pedem o login
/// de novo.
/// </summary>
public static class AdminSecurity
{
    public const string HttpClientName = "keycloak-account";

    /// <summary>Só as ações que a tela oferece chegam ao Keycloak.</summary>
    public static string? Action(string? action) => action switch
    {
        "webauthn-register" or "CONFIGURE_TOTP" or "CONFIGURE_RECOVERY_AUTHN_CODES" => action,
        not null when action.StartsWith("delete_credential:", StringComparison.Ordinal)
            && Guid.TryParse(action["delete_credential:".Length..], out _) => action,
        _ => null
    };

    public static void MapAdminSecurity(this WebApplication app)
    {
        var security = app.MapGroup("/bff/admin/security").RequireAuthorization(AdminSession.Policy);
        var realm = app.Configuration["Auth:AdminAuthority"]!.TrimEnd('/');

        security.MapGet("", async (HttpContext context, IHttpClientFactory clients, CancellationToken ct) =>
        {
            using var client = await ClientAsync(context, clients);
            var devices = await client.GetFromJsonAsync<JsonArray>($"{realm}/account/sessions/devices", ct);
            var credentials = await client.GetFromJsonAsync<JsonArray>($"{realm}/account/credentials", ct);
            var factors = Factors(credentials!);

            // O Keycloak pede primeiro o fator mais antigo; o desenho pede a passkey primeiro.
            if (factors.FirstOrDefault(f => f.Type == "webauthn") is { } passkey)
                await client.PostAsync($"{realm}/account/credentials/{passkey.Id}/moveToFirst", null, ct);

            // Os eventos pedem o papel view-events; sem ele, a tela mostra só a auditoria.
            using var events = await client.GetAsync(
                $"{realm.Replace("/realms/", "/admin/realms/")}/events?type=LOGIN&type=LOGIN_ERROR&max=50", ct);
            var signIns = events.StatusCode == HttpStatusCode.OK
                ? SignIns((await events.Content.ReadFromJsonAsync<JsonArray>(ct))!, factors)
                : null;

            return Results.Ok(new AdminSecurityView(Sessions(devices!), factors, signIns));
        });

        security.MapDelete("/sessions/{id}", async (string id, HttpContext context, IHttpClientFactory clients,
            CancellationToken ct) =>
        {
            using var client = await ClientAsync(context, clients);
            using var response = await client.DeleteAsync($"{realm}/account/sessions/{Uri.EscapeDataString(id)}", ct);
            return response.IsSuccessStatusCode ? Results.NoContent() : Results.StatusCode((int)response.StatusCode);
        });

        security.MapDelete("/sessions", async (HttpContext context, IHttpClientFactory clients, CancellationToken ct) =>
        {
            using var client = await ClientAsync(context, clients);
            using var response = await client.DeleteAsync($"{realm}/account/sessions?current=false", ct);
            return response.IsSuccessStatusCode ? Results.NoContent() : Results.StatusCode((int)response.StatusCode);
        });
    }

    private static async Task<HttpClient> ClientAsync(HttpContext context, IHttpClientFactory clients)
    {
        var client = clients.CreateClient(HttpClientName);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            await context.GetTokenAsync(AdminSession.Cookie, "access_token"));
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    private static List<AdminOpenSession> Sessions(JsonArray devices) =>
    [
        .. from device in devices
           from session in device!["sessions"]!.AsArray()
           select new AdminOpenSession(
               (string)session!["id"]!,
               (bool?)session["current"] ?? false,
               // "Chrome/161.0.1" vira "Chrome".
               ((string?)session["browser"])?.Split('/')[0] ?? "Navegador",
               (string?)device["os"] ?? "",
               (bool?)device["mobile"] ?? false,
               (string?)session["ipAddress"] ?? "",
               DateTimeOffset.FromUnixTimeSeconds((long)session["started"]!),
               DateTimeOffset.FromUnixTimeSeconds((long)session["lastAccess"]!))
           into found
           orderby found.Current descending, found.LastAccess descending
           select found
    ];

    private static List<AdminFactor> Factors(JsonArray credentials)
    {
        var factors = new List<AdminFactor>();
        foreach (var group in credentials)
        {
            if ((string?)group!["category"] != "two-factor")
                continue;
            foreach (var item in group["userCredentialMetadatas"]!.AsArray())
            {
                var credential = item!["credential"]!;
                var data = (string?)credential["credentialData"] is { } json ? JsonNode.Parse(json) : null;
                factors.Add(new AdminFactor(
                    (string)credential["id"]!,
                    (string)group["type"]!,
                    (string?)credential["userLabel"],
                    DateTimeOffset.FromUnixTimeMilliseconds((long)credential["createdDate"]!),
                    (int?)data?["remainingCodes"],
                    (int?)data?["totalCodes"]));
            }
        }
        return factors;
    }

    private static List<AdminSignIn> SignIns(JsonArray events, IReadOnlyList<AdminFactor> factors)
    {
        var rows = new List<AdminSignIn>();
        foreach (var entry in events)
        {
            var details = entry!["details"];
            var refused = (string?)entry["type"] == "LOGIN_ERROR";
            var type = (string?)details?["credential_type"]
                ?? factors.FirstOrDefault(f => f.Id == (string?)details?["selected_credential_id"])?.Type;
            // Entrada reaproveitando a sessão (sem fator nenhum) não é uma entrada nova.
            if (!refused && type is null && details?["selected_credential_id"] is null)
                continue;
            var row = new AdminSignIn(
                DateTimeOffset.FromUnixTimeMilliseconds((long)entry["time"]!),
                refused,
                type,
                (string?)entry["ipAddress"] ?? "",
                1);
            if (refused && rows is [.., { Refused: true } last] && last.Ip == row.Ip
                && last.At - row.At < TimeSpan.FromMinutes(15))
                rows[^1] = last with { Attempts = last.Attempts + 1 };
            else
                rows.Add(row);
        }
        return [.. rows.Take(10)];
    }
}
