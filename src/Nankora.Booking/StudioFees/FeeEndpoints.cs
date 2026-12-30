using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Nankora.Booking.Data;
using Nankora.Booking.Endpoints;
using Nankora.Booking.Studio;

namespace Nankora.Booking.StudioFees;

public record FeeSettings(bool Enabled, string? Place, string? Model, decimal? Value, string? Cycle, int? DueDay,
    bool Reminder, int ReminderDays);

/// <summary>O mês corrente: o realizado e o que sobra depois da taxa.</summary>
public record FeeMonth(DateOnly From, decimal Realized, decimal Fee, decimal Keep);

/// <summary><c>Fee</c> é nulo para quem nunca configurou.</summary>
public record FeeStatement(FeeSettings? Fee, DateOnly Today, decimal Due, FeeMonth? Month,
    IReadOnlyList<ChargeView> Charges);

public record FeePayment(DateOnly? PaidOn, decimal? Amount, string? Note, int? Days);

/// <summary>Sem <c>Amount</c>, a cobrança volta ao valor calculado.</summary>
public record FeeAmount(decimal? Amount);

public record FeeContact(string TattooerName, string TattooerEmail, string Place, decimal Amount, DateOnly DueOn,
    bool Open, string PanelLink);

/// <summary>A taxa do estúdio: só o tatuador vê, e o Nankora não paga nem cobra, só faz a conta.</summary>
public static class FeeEndpoints
{
    private const int MaxReminderDays = 7;

    public static void MapStudioFeeEndpoints(this IEndpointRouteBuilder app)
    {
        var studio = app.MapGroup("/v1/studio/fee").RequireAuthorization(BookingEndpoints.TattooerPolicy);
        studio.MapGet("", GetAsync);
        studio.MapPut("", PutAsync);
        studio.MapGet("/statement", StatementAsync);
        studio.MapPost("/charges/{chargeId:guid}/pay", PayAsync);
        studio.MapDelete("/charges/{chargeId:guid}/pay", UndoAsync);
        studio.MapPut("/charges/{chargeId:guid}/amount", AmountAsync);
        app.MapGet("/internal/v1/studio-fee/charges/{chargeId:guid}/contact", ContactAsync)
            .RequireAuthorization(BookingEndpoints.InternalPolicy);
    }

    private static async Task<IResult> GetAsync(ClaimsPrincipal user, BookingDbContext db, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var fee = await db.StudioFees.AsNoTracking().SingleOrDefaultAsync(ct);
        // Quem nunca configurou recebe os campos vazios, sem valor inventado.
        return Results.Ok(fee is null
            ? new FeeSettings(false, null, null, null, null, null, false, 0)
            : Settings(fee));
    }

    private static async Task<IResult> PutAsync(FeeSettings request, ClaimsPrincipal user, BookingDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        var cycle = request.Model == FeeRules.PerMonth ? FeeRules.Monthly : request.Cycle;
        if (request.Enabled && Validate(request, cycle) is { Count: > 0 } errors)
            return Results.ValidationProblem(errors);

        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        // Antes de mudar: o que já terminou fecha com o que valia até aqui.
        var today = await TodayAsync(db, tenantId, clock, ct);
        var fee = await FeeLedger.CloseDueAsync(db, today.Day, ct);

        if (!request.Enabled)
        {
            // Desligar só para os lembretes e o Início: os valores e o histórico ficam.
            if (fee is not null)
            {
                fee.Enabled = false;
                fee.UpdatedAt = clock.GetUtcNow();
            }
        }
        else
        {
            var start = FeeRules.PeriodOf(cycle!, today.Day).From;
            if (fee is null)
                db.StudioFees.Add(fee = new StudioFee
                {
                    TenantId = tenantId, Place = "", Model = "", Cycle = "", ChargeFrom = start
                });
            // Religar não cobra o tempo em que ficou desligada.
            else if (!fee.Enabled && fee.ChargeFrom < start)
                fee.ChargeFrom = start;
            fee.Enabled = true;
            fee.Place = request.Place!.Trim();
            fee.Model = request.Model!;
            fee.Value = request.Value!.Value;
            fee.Cycle = cycle!;
            fee.DueDay = request.DueDay!.Value;
            fee.Reminder = request.Reminder;
            fee.ReminderDays = Math.Clamp(request.ReminderDays, 0, MaxReminderDays);
            fee.UpdatedAt = clock.GetUtcNow();
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(fee is null ? request with { Enabled = false } : Settings(fee));
    }

    private static Dictionary<string, string[]> Validate(FeeSettings request, string? cycle)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.Place?.Trim() is not { Length: > 0 and <= 80 })
            errors["place"] = ["Informe onde você tatua, com até 80 letras."];
        if (request.Model is not (FeeRules.PerDay or FeeRules.PerMonth or FeeRules.Percent))
            errors["model"] = ["Escolha como o estúdio cobra."];
        var max = request.Model == FeeRules.Percent ? 100 : 100_000;
        if (request.Value is not { } value || value <= 0 || value > max)
            errors["value"] = [request.Model == FeeRules.Percent
                ? "Informe a porcentagem, de 1 a 100."
                : "Informe o valor, maior que zero e até R$ 100.000."];
        if (cycle is not (FeeRules.Weekly or FeeRules.Fortnightly or FeeRules.Monthly))
            errors["cycle"] = ["Escolha de quanto em quanto tempo você acerta."];
        else if (cycle == FeeRules.Monthly ? request.DueDay is not (>= 1 and <= 31) : request.DueDay is not (>= 0 and <= 6))
            errors["dueDay"] = [cycle == FeeRules.Monthly ? "Informe o dia do acerto, de 1 a 31." : "Escolha o dia do acerto."];
        if (request.ReminderDays is < 0 or > MaxReminderDays)
            errors["reminderDays"] = [$"O aviso pode ser de 0 a {MaxReminderDays} dias antes."];
        return errors;
    }

    private static async Task<IResult> StatementAsync(ClaimsPrincipal user, BookingDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var today = await TodayAsync(db, tenantId, clock, ct);
        var fee = await FeeLedger.CloseDueAsync(db, today.Day, ct);

        var unpaid = await db.StudioFeeCharges.AsNoTracking().Where(c => c.PaidOn == null)
            .OrderByDescending(c => c.PeriodFrom).Take(FeeLedger.MaxCharges).ToListAsync(ct);
        var paid = await db.StudioFeeCharges.AsNoTracking().Where(c => c.PaidOn != null)
            .OrderByDescending(c => c.PeriodFrom).Take(FeeLedger.MaxCharges).ToListAsync(ct);
        var charges = await FeeLedger.ViewsAsync(db, today.Zone, [.. unpaid, .. paid], ct);

        FeeMonth? month = null;
        if (fee is { Enabled: true })
            month = await MonthAsync(db, today.Zone, fee, today.Day, ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(new FeeStatement(fee is null ? null : Settings(fee), today.Day,
            charges.Where(c => c.PaidOn is null).Sum(c => c.Amount), month, charges));
    }

    /// <summary>
    /// Cada sessão do mês conta pelo modelo do período dela: o fechado, ou o de agora. Cobrança com valor digitado
    /// ou paga vale esse valor, inteiro, no mês em que o período termina.
    /// </summary>
    private static async Task<FeeMonth> MonthAsync(BookingDbContext db, TimeZoneInfo zone, StudioFee fee, DateOnly today,
        CancellationToken ct)
    {
        var (from, to) = FeeRules.PeriodOf(FeeRules.Monthly, today);
        var done = await FeeLedger.DoneAsync(db, zone, from, to, ct);
        var closed = await db.StudioFeeCharges.AsNoTracking().Where(c => c.PeriodTo >= from && c.PeriodFrom <= to)
            .ToListAsync(ct);
        var settled = closed.Where(c => (c.PaidAmount ?? c.CustomAmount) is not null).ToList();
        var byTerms = done.Where(s => !settled.Any(c => s.Day >= c.PeriodFrom && s.Day <= c.PeriodTo)).GroupBy(s => closed.FirstOrDefault(c => s.Day >= c.PeriodFrom && s.Day <= c.PeriodTo) is { } charge
            ? (charge.Model, charge.Value)
            : (fee.Model, fee.Value)).ToList();
        var total = byTerms.Where(g => g.Key.Item1 != FeeRules.PerMonth)
            .Sum(g => FeeRules.Amount(g.Key.Item1, g.Key.Item2, [.. g]));
        total += settled.Where(c => c.PeriodTo <= to).Sum(c => (c.PaidAmount ?? c.CustomAmount)!.Value);
        // A fixa do mês entra uma vez, com ou sem sessão.
        if (fee.Model == FeeRules.PerMonth)
            total += fee.Value;
        var realized = Math.Round(done.Sum(s => s.Value), 2);
        return new FeeMonth(from, realized, total, realized - total);
    }

    private static async Task<IResult> PayAsync(Guid chargeId, FeePayment payment, ClaimsPrincipal user,
        BookingDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var today = await TodayAsync(db, tenantId, clock, ct);
        await FeeLedger.LockAsync(db, ct);
        var charge = await db.StudioFeeCharges.SingleOrDefaultAsync(c => c.Id == chargeId, ct);
        if (charge is null)
            return Results.NotFound();
        if (charge.PaidOn is not null)
            return Results.Problem("Esta cobrança já está marcada como paga.", statusCode: StatusCodes.Status409Conflict);

        var errors = new Dictionary<string, string[]>();
        var paidOn = payment.PaidOn ?? today.Day;
        if (paidOn > today.Day || paidOn < charge.PeriodFrom)
            errors["paidOn"] = ["A data do pagamento vai do começo do período até hoje."];
        if (payment.Amount is < 0 or > 1_000_000_000)
            errors["amount"] = ["Informe o valor pago."];
        var length = charge.PeriodTo.DayNumber - charge.PeriodFrom.DayNumber + 1;
        if (payment.Days is { } days && (charge.Model != FeeRules.PerDay || days < 1 || days > length))
            errors["days"] = [$"Informe os dias a pagar, de 1 a {length}."];
        if (payment.Note?.Trim().Length > 200)
            errors["note"] = ["A anotação pode ter até 200 letras."];
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var sessions = await FeeLedger.DoneAsync(db, today.Zone, charge.PeriodFrom, charge.PeriodTo, ct);
        charge.PaidOn = paidOn;
        charge.PaidDays = payment.Days;
        charge.PaidAmount = Math.Round(payment.Amount ?? charge.CustomAmount
            ?? FeeRules.Amount(charge.Model, charge.Value, sessions, payment.Days), 2);
        charge.PaidSessions = sessions.Count;
        charge.Note = string.IsNullOrWhiteSpace(payment.Note) ? null : payment.Note.Trim();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> UndoAsync(Guid chargeId, ClaimsPrincipal user, BookingDbContext db,
        CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        await FeeLedger.LockAsync(db, ct);
        var charge = await db.StudioFeeCharges.SingleOrDefaultAsync(c => c.Id == chargeId, ct);
        if (charge is null)
            return Results.NotFound();
        charge.PaidOn = null;
        charge.PaidAmount = null;
        charge.PaidDays = null;
        charge.PaidSessions = null;
        charge.Note = null;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> AmountAsync(Guid chargeId, FeeAmount request, ClaimsPrincipal user,
        BookingDbContext db, CancellationToken ct)
    {
        if (await db.StudioOfAsync(user, ct) is not { } tenantId)
            return Results.Forbid();
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        await FeeLedger.LockAsync(db, ct);
        var charge = await db.StudioFeeCharges.SingleOrDefaultAsync(c => c.Id == chargeId, ct);
        if (charge is null)
            return Results.NotFound();
        var amount = request.Amount is { } typed ? Math.Round(typed, 2) : (decimal?)null;
        // Em aberto, zero sumiria com a cobrança da lista; paga, zero é um acerto válido.
        if (amount is < 0 or > 1_000_000_000 || (charge.PaidOn is null && amount == 0)
            || (charge.PaidOn is not null && amount is null))
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["amount"] = ["Informe o valor."] });
        charge.CustomAmount = amount;
        // Paga: digitar o valor é também dar por vistas as sessões que entraram depois.
        if (charge.PaidOn is not null)
        {
            var zone = await Orders.SessionEndpoints.ZoneAsync(db, tenantId, ct);
            charge.PaidAmount = amount;
            charge.PaidSessions = (await FeeLedger.DoneAsync(db, zone, charge.PeriodFrom, charge.PeriodTo, ct)).Count;
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ContactAsync(Guid chargeId, Guid tenantId, BookingDbContext db,
        IConfiguration configuration, CancellationToken ct)
    {
        await using var transaction = await db.BeginTenantTransactionAsync(tenantId, ct);
        var charge = await db.StudioFeeCharges.AsNoTracking().SingleOrDefaultAsync(c => c.Id == chargeId, ct);
        if (charge is null)
            return Results.NotFound();
        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == tenantId, ct);
        var fee = await db.StudioFees.AsNoTracking().SingleOrDefaultAsync(ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(tenant.TimeZone);
        var view = (await FeeLedger.ViewsAsync(db, zone, [charge], ct)).SingleOrDefault();
        return Results.Ok(new FeeContact(tenant.DisplayName, tenant.Email, charge.Place, view?.Amount ?? 0, charge.DueOn,
            // Paga, desligada ou sem valor: não há o que lembrar.
            fee is { Enabled: true, Reminder: true } && view is { PaidOn: null },
            $"{configuration["Web:BaseUrl"]}/painel/faturamento/taxa"));
    }

    private static async Task<(DateOnly Day, TimeZoneInfo Zone)> TodayAsync(BookingDbContext db, Guid tenantId,
        TimeProvider clock, CancellationToken ct)
    {
        var zone = await Orders.SessionEndpoints.ZoneAsync(db, tenantId, ct);
        return (FeeLedger.Day(clock.GetUtcNow(), zone), zone);
    }

    private static FeeSettings Settings(StudioFee f) =>
        new(f.Enabled, f.Place, f.Model, f.Value, f.Cycle, f.DueDay, f.Reminder, f.ReminderDays);
}
