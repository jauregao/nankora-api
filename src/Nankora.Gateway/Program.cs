using System.Net.Http.Headers;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Nankora.Gateway;
using Nankora.ServiceDefaults;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Yarp.ReverseProxy.Transforms;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults("nankora-gateway");
var config = builder.Configuration;

var site = new SiteAddresses(config["App:Domain"]);

// BFF (ADR 0008): o navegador só recebe um cookie HttpOnly; o token fica no gateway.
var authentication = builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme);
authentication
    .AddCookie(options =>
    {
        // Vale no site principal e na página de cada estúdio (ADR 0037).
        options.Cookie = new SiteCookie(site);
        options.Cookie.Name = "nankora.session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        // A sessão acompanha a do Keycloak, renovando o token; este é o teto (o mesmo padrão do SSO, 10 h).
        options.ExpireTimeSpan = TimeSpan.FromHours(10);
        options.SlidingExpiration = false;
        options.Events.OnValidatePrincipal = SessionRenewal.RenewAsync;
        // API responde 401/403 em vez de redirecionar para uma página de login.
        options.Events.OnRedirectToLogin = context => Respond(context.Response, StatusCodes.Status401Unauthorized);
        options.Events.OnRedirectToAccessDenied = context => Respond(context.Response, StatusCodes.Status403Forbidden);
    })
    .AddOpenIdConnect(options =>
    {
        options.Authority = config["Auth:Authority"];
        options.ClientId = "nankora-gateway";
        options.ClientSecret = config["GATEWAY_CLIENT_SECRET"];
        options.ResponseType = "code";
        options.ResponseMode = "query";
        options.UsePkce = true;
        options.SaveTokens = true;
        options.MapInboundClaims = false;
        options.TokenValidationParameters.NameClaimType = "preferred_username";
        options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
        options.CorrelationCookie.SameSite = SameSiteMode.Lax;
        options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.NonceCookie.SameSite = SameSiteMode.Lax;
        options.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.Events.OnRedirectToIdentityProvider = context =>
        {
            if (context.Properties.Items.TryGetValue("prompt", out var prompt))
                context.ProtocolMessage.Prompt = prompt;
            if (context.Properties.Items.TryGetValue("action", out var action))
                context.ProtocolMessage.SetParameter("kc_action", action);
            if (context.Properties.Items.TryGetValue("login_hint", out var hint))
                context.ProtocolMessage.LoginHint = hint;
            return Task.CompletedTask;
        };
    });
authentication.AddAdminSession(config, builder.Environment.IsDevelopment());
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient(AdminSecurity.HttpClientName);
builder.Services.AddAuthorizationBuilder().AddPolicy(AdminSession.Policy, policy => policy
    .AddAuthenticationSchemes(AdminSession.Cookie).RequireAuthenticatedUser());

// Em produção a conexão é sempre HTTPS: os cookies das duas sessões e os do login nunca saem sem a marca.
if (builder.Environment.IsProduction())
{
    builder.Services.PostConfigureAll<CookieAuthenticationOptions>(options =>
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always);
    builder.Services.PostConfigureAll<OpenIdConnectOptions>(options =>
    {
        options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
        options.NonceCookie.SecurePolicy = CookieSecurePolicy.Always;
    });
}

// As chaves que protegem o cookie ficam numa pasta que sobrevive ao reinício e é a mesma entre as cópias.
var keysPath = config["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(keysPath))
    builder.Services.AddDataProtection().SetApplicationName("nankora-gateway")
        .PersistKeysToFileSystem(new DirectoryInfo(keysPath));

// O IP do visitante vem em X-Forwarded-For, mas só de um proxy conhecido (o da frente e o servidor da página).
// A própria máquina já é conhecida; em produção, as redes deles vão na configuração, separadas por vírgula.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    // O protocolo também: é dele que saem o endereço de retorno do login e o HSTS.
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (var network in (config["ForwardedHeaders:KnownNetworks"] ?? "")
                 .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
});

// Limite por IP nas rotas públicas, em memória (ADR 0012).
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("public", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
    // A página de um estúdio abre dezenas de fotos de uma vez.
    options.AddPolicy("media", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1) }));
    // Pedidos são de quem está logado, e uma tela lê o pedido e até três fotos: o limite é mais folgado.
    options.AddPolicy("orders", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) }));
    // O chat gasta cota do modelo: tem um limite menor, por usuário (a rota exige sessão).
    options.AddPolicy("chat", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirstValue("sub") ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

builder.Services.AddReverseProxy()
    .LoadFromConfig(config.GetSection("ReverseProxy"))
    .AddTransforms(transforms => transforms.AddRequestTransform(async context =>
    {
        // O que o navegador mandou de credencial não passa adiante; só o token da sessão.
        context.ProxyRequest.Headers.Remove("Cookie");
        context.ProxyRequest.Headers.Authorization = null;

        // A administração vai com o token do cookie dela; as outras rotas, nunca com ele.
        var admin = context.HttpContext.Request.Path.StartsWithSegments("/v1/admin");
        var token = admin
            ? await context.HttpContext.GetTokenAsync(AdminSession.Cookie, "access_token")
            : context.HttpContext.User.Identity?.IsAuthenticated == true
                ? await context.HttpContext.GetTokenAsync(CookieAuthenticationDefaults.AuthenticationScheme, "access_token")
                : null;
        if (token is not null)
        {
            context.ProxyRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }));

builder.Services.AddHealthChecks();

var app = builder.Build();

app.UseForwardedHeaders();
if (app.Environment.IsProduction())
{
    if (string.IsNullOrWhiteSpace(keysPath))
        app.Logger.LogWarning("Sem DataProtection:KeysPath, reiniciar o gateway desloga todo mundo.");
    app.UseHsts();
}
// Nada daqui é página para ser embutida em outro site, nem arquivo para o navegador adivinhar o tipo.
app.Use((context, next) =>
{
    var headers = context.Response.Headers;
    headers.XContentTypeOptions = "nosniff";
    headers.XFrameOptions = "DENY";
    headers.ContentSecurityPolicy = "frame-ancestors 'none'";
    headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    return next(context);
});
app.UseAuthentication();

// CSRF: um site de outra origem não consegue enviar este cabeçalho sem permissão de CORS, que não damos.
app.Use(async (context, next) =>
{
    var safe = HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)
        || HttpMethods.IsOptions(context.Request.Method);
    if (!safe && (context.User.Identity?.IsAuthenticated == true || context.Request.Path.StartsWithSegments("/v1/admin")
        || context.Request.Path.StartsWithSegments("/bff/admin"))
        && !context.Request.Headers.ContainsKey("X-CSRF"))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});

app.UseAuthorization();
app.UseRateLimiter();

// O mesmo desafio do login, abrindo direto a tela de cadastro do Keycloak.
// login_hint é o e-mail que a pessoa já digitou: o Keycloak preenche o campo com ele.
app.MapGet("/bff/register", (HttpRequest request, string? returnUrl, [FromQuery(Name = "login_hint")] string? loginHint) =>
{
    var properties = new AuthenticationProperties { RedirectUri = site.Return(request, returnUrl) ?? "/bff/user" };
    properties.Items["prompt"] = "create";
    if (loginHint is { Length: > 0 and <= 254 } && !loginHint.Any(char.IsControl))
        properties.Items["login_hint"] = loginHint;
    return Results.Challenge(properties, [OpenIdConnectDefaults.AuthenticationScheme]);
});

// O login começa sempre no site principal, que é o endereço cadastrado no Keycloak; o returnUrl diz para
// onde voltar e só aceita endereço do próprio site.
app.MapGet("/bff/login", (HttpRequest request, string? returnUrl) => Results.Challenge(
    new AuthenticationProperties { RedirectUri = site.Return(request, returnUrl) ?? "/bff/user" },
    [OpenIdConnectDefaults.AuthenticationScheme]));

// Trocar a senha é no Keycloak: ele pede a atual quando precisa e volta para o app.
app.MapGet("/bff/password", (HttpRequest request, string? returnUrl) =>
{
    var properties = new AuthenticationProperties { RedirectUri = site.Return(request, returnUrl) ?? "/bff/user" };
    properties.Items["action"] = "UPDATE_PASSWORD";
    return Results.Challenge(properties, [OpenIdConnectDefaults.AuthenticationScheme]);
}).RequireAuthorization();

app.MapGet("/bff/user", (ClaimsPrincipal user) => Results.Ok(new
{
    name = user.Identity!.Name,
    email = user.FindFirstValue("email"),
    roles = user.FindAll("roles").Select(r => r.Value),
    logoutUrl = $"/bff/logout?sid={user.FindFirstValue("sid")}"
})).RequireAuthorization();

// O sid na URL impede que outro site derrube a sessão com um link.
app.MapGet("/bff/logout", (HttpRequest request, ClaimsPrincipal user, string? sid, string? returnUrl) =>
    sid is not null && sid == user.FindFirstValue("sid")
        ? Results.SignOut(new AuthenticationProperties { RedirectUri = site.Return(request, returnUrl) ?? "/" },
            [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme])
        : Results.BadRequest()).RequireAuthorization();

app.MapAdminSession(IsLocalPath);
app.MapAdminSecurity();
app.MapHealthChecks("/health");
app.MapReverseProxy();

app.Run();

static bool IsLocalPath(string? path) =>
    path is ['/', ..] && path is not ['/', '/' or '\\', ..] && !path.Any(char.IsControl);

static Task Respond(HttpResponse response, int status)
{
    response.StatusCode = status;
    return Task.CompletedTask;
}
