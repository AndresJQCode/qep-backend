using BuildingBlocks.Application;
using FluentValidation;

namespace Modules.Wms.Application;

public sealed record AssignRfidTagsCommand(Guid TenantId, Guid VariantId, IReadOnlyList<string> Epcs, bool Reassign)
    : ICommand<RfidTagAssignmentDto>
{
    public static AssignRfidTagsCommand From(Guid tenantId, AssignRfidTagsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, request.VariantId, request.Epcs ?? [], request.Reassign);
    }
}

public sealed class AssignRfidTagsValidator : AbstractValidator<AssignRfidTagsCommand>
{
    public AssignRfidTagsValidator()
    {
        RuleFor(command => command.Epcs).EpcCount();
        RuleForEach(command => command.Epcs).EpcFormat().When(command => RfidEpcRules.HasValidCount(command.Epcs));
    }
}
