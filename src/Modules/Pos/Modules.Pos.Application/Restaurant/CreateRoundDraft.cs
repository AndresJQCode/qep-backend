using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application.Restaurant;

/// <param name="Text">La comanda dictada: lo que dijo el cliente, en texto.</param>
public sealed record CreateRoundDraftCommand(Guid TenantId, Guid CheckId, string? Text) : ICommand<RoundDraftDto>;

public sealed class CreateRoundDraftValidator : AbstractValidator<CreateRoundDraftCommand>
{
    public CreateRoundDraftValidator()
    {
        RuleFor(command => command.Text)
            .NotEmpty()
            .WithMessage("Escribe o dicta lo que pide el cliente.")
            .Must(text => text is null || text.Trim().Length <= RestaurantLimits.DictatedTextMaxLength)
            .WithMessage($"La comanda dictada admite máximo {RestaurantLimits.DictatedTextMaxLength} caracteres.");
    }
}

/// <summary>
/// <c>POST /restaurant/checks/{checkId}/round-draft</c> (spec 980): la IA propone un borrador de comanda a partir de lo dictado. No envía
/// nada a cocina ni toca la cuenta. Dos transacciones cortas con la llamada en medio: la primera cuenta el tope y deja el intento en
/// <c>Pending</c>; la segunda lo completa y audita. Lo dictado, el menú y la respuesta no se guardan.
/// </summary>
public sealed class CreateRoundDraftHandler(
    IExecutionContext executionContext,
    IValidator<CreateRoundDraftCommand> validator,
    IMembershipDirectory membershipDirectory,
    ITableCheckRepository checks,
    IRestaurantAiAnalyst analyst,
    ITenantDefaultCurrency tenantDefaultCurrency,
    IRestaurantMenuReader menuReader,
    IPosProductLookup products,
    IRoundDraftRequestRepository requests,
    IPosUnitOfWork unitOfWork,
    IPosAuditPublisher auditPublisher,
    RoundDraftLimits limits,
    IClock clock)
    : ICommandHandler<CreateRoundDraftCommand, RoundDraftDto>
{
    private static readonly TimeSpan ProviderRetryAfter = TimeSpan.FromSeconds(30);

    public async Task<RoundDraftDto> HandleAsync(CreateRoundDraftCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        PosAuthorization.EnsureAuthorized(executionContext, command.TenantId, RestaurantPermissions.TableServe);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var text = command.Text!.Trim();
        var member = await PosCashierResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var check = await checks.FindAsync(
                command.TenantId, new TableCheckId(command.CheckId), forUpdate: false, cancellationToken)
            ?? throw TableCheckErrors.NotFound(command.CheckId);
        check.EnsureOpen();
        if (!(await analyst.DescribeAsync(command.TenantId, cancellationToken)).Available)
        {
            throw Unavailable();
        }

        // Sin candado, para no leer el menú de quien ya está en su tope; el que decide es el de StartAsync.
        await EnsureWithinLimitAsync(command.TenantId, member, clock.UtcNow, cancellationToken);
        var currency = check.Currency ?? await tenantDefaultCurrency.GetAsync(command.TenantId, cancellationToken);
        var menu = RoundDraftMenu.Select(
            await menuReader.ListAsync(command.TenantId, currency, RoundDraftMenu.MaxRead, cancellationToken),
            text,
            limits.MaxMenuProducts);
        var request = await StartAsync(command, member, cancellationToken);

        // Desde aquí sin el token de quien llama: el proveedor cobra aunque el celular corte, así que se espera y se registra. El tope de
        // tiempo lo pone el cliente del proveedor.
        var result = await analyst.AnalyzeAsync(
            new RestaurantAiAsk(
                command.TenantId, RoundDraftPrompt.Purpose, RoundDraftPrompt.Instructions, menu.InputJson, text,
                RoundDraftPrompt.OutputSchemaJson),
            CancellationToken.None);
        RoundDraftDto? draft;
        try
        {
            draft = result is { Outcome: RestaurantAiOutcome.Ok, OutputJson: { } json }
                ? await ResolveAsync(command.TenantId, currency, json, menu)
                : null;
        }
        catch
        {
            await RecordFailureAsync(request, UsageOf(result));
            throw;
        }

        var (status, errorCode) = result.Outcome switch
        {
            RestaurantAiOutcome.Ok when draft is not null => (RoundDraftRequestStatus.Ok, (string?)null),
            RestaurantAiOutcome.Ok or RestaurantAiOutcome.InvalidAnswer =>
                (RoundDraftRequestStatus.InvalidAnswer, RoundDraftErrorCodes.InvalidAnswer),
            RestaurantAiOutcome.Unavailable =>
                (RoundDraftRequestStatus.Unavailable, result.Reason ?? RoundDraftErrorCodes.Unavailable),
            RestaurantAiOutcome.RateLimited => (RoundDraftRequestStatus.RateLimited, RoundDraftErrorCodes.RateLimited),
            _ => (RoundDraftRequestStatus.ProviderFailed, result.Reason ?? RoundDraftErrorCodes.ProviderFailed),
        };
        await CompleteAsync(request, status, errorCode, UsageOf(result));

        return status switch
        {
            RoundDraftRequestStatus.Ok => draft!,
            RoundDraftRequestStatus.Unavailable => throw Unavailable(),
            RoundDraftRequestStatus.RateLimited =>
                throw new RoundDraftRateLimitedException(
                    result.RetryAfter ?? ProviderRetryAfter, RoundDraftRateLimitedException.ProviderBusy),
            RoundDraftRequestStatus.InvalidAnswer => throw new UpstreamServiceException(
                RoundDraftErrorCodes.InvalidAnswer, "La IA respondió algo que no se puede usar. Intenta de nuevo."),
            _ => throw new UpstreamServiceException(
                RoundDraftErrorCodes.ProviderFailed,
                "No pudimos hablar con el proveedor de IA. Intenta de nuevo en unos minutos."),
        };
    }

    // El candado pone en fila dos dictados del mismo mesero: el segundo cuenta el primero. Con él tomado sólo se consulta Pos.
    private async Task<RoundDraftRequest> StartAsync(
        CreateRoundDraftCommand command, MemberId member, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await requests.LockMemberAsync(command.TenantId, member, cancellationToken);

        var now = clock.UtcNow;
        await EnsureWithinLimitAsync(command.TenantId, member, now, cancellationToken);

        var request = RoundDraftRequest.Start(Guid.CreateVersion7(), command.TenantId, command.CheckId, member, now);
        requests.Add(request);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return request;
    }

    private async Task EnsureWithinLimitAsync(
        Guid tenantId, MemberId member, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var times = await requests.ListMemberTimesAsync(tenantId, member, now - TimeSpan.FromDays(1), cancellationToken);
        if (limits.RetryAfter(times, now) is { } wait)
        {
            throw new RoundDraftRateLimitedException(wait);
        }
    }

    // Lo que el modelo eligió se comprueba otra vez contra el catálogo, con la misma regla de POST /rounds: un producto apagado mientras
    // pensaba tampoco sale, y el nombre es el del catálogo.
    private async Task<RoundDraftDto?> ResolveAsync(Guid tenantId, string currency, string json, RoundDraftMenu menu)
    {
        if (RoundDraftAnswer.TryRead(json, menu.Refs) is not { } proposal)
        {
            return null;
        }

        var found = await products.FindManyAsync(tenantId, proposal.VariantIds, CancellationToken.None);
        var sellable = found.Values
            .Where(product => PosProductMapping.UnsellableReason(product, currency) is null)
            .ToDictionary(product => product.VariantId, product => product.Name);
        return RoundDraftAnswer.TryResolve(proposal, sellable);
    }

    // Con CancellationToken.None: lo pagado queda registrado aunque el cliente haya cortado.
    private async Task CompleteAsync(
        RoundDraftRequest request, RoundDraftRequestStatus status, string? errorCode, RoundDraftUsage usage)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(CancellationToken.None);
        var now = clock.UtcNow;
        request.Complete(status, errorCode, usage, now);
        auditPublisher.Publish(
            request.TenantId,
            executionContext.SubjectId,
            "restaurant.round.drafted",
            "round_draft_request",
            request.Id.ToString(),
            status == RoundDraftRequestStatus.Ok ? "success" : "failure",
            [
                $"check:{request.CheckId}",
                $"status:{status}",
                $"provider:{usage.Provider}",
                $"model:{usage.Model}",
                string.Create(CultureInfo.InvariantCulture, $"inputTokens:{usage.InputTokens}"),
                string.Create(CultureInfo.InvariantCulture, $"outputTokens:{usage.OutputTokens}"),
            ],
            now);
        await unitOfWork.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
    }

    // La respuesta ya se pagó y no se pudo usar: queda con su consumo. Sube la excepción original, también si registrarla falla.
    private async Task RecordFailureAsync(RoundDraftRequest request, RoundDraftUsage usage)
    {
        try
        {
            await CompleteAsync(request, RoundDraftRequestStatus.InvalidAnswer, RoundDraftErrorCodes.InvalidAnswer, usage);
        }
        catch (Exception)
        {
            // La fila queda Pending, como la de un proceso que murió.
        }
    }

    private static RoundDraftUsage UsageOf(RestaurantAiResult result) =>
        new(result.Provider, result.Model, result.InputTokens, result.OutputTokens);

    private static PosDomainException Unavailable() => new(
        RoundDraftErrorCodes.Unavailable, "La IA no está disponible en tu organización: arma la comanda desde el menú.");
}
