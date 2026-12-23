using BlueChat.Infrastructure.Identity;
using FluentValidation;
using MediatR;

namespace BlueChat.Application.Features.Apps;

/// <summary>The organisation's messages for the caller from BlueAdmin (P-CHAT-18); empty when there are none to show.</summary>
public sealed record GetOrganisationMessages : IRequest<IReadOnlyList<OrganisationMessage>>;

public sealed class GetOrganisationMessagesHandler(OrganisationMessages messages) : IRequestHandler<GetOrganisationMessages, IReadOnlyList<OrganisationMessage>>
{
    public Task<IReadOnlyList<OrganisationMessage>> Handle(GetOrganisationMessages request, CancellationToken ct) => messages.ListAsync(ct);
}

/// <summary>What the caller did with a message: SHOWN, CLICKED or DISMISSED.</summary>
public sealed record ReportOrganisationMessage(string Id, string Event) : IRequest<bool>;

public sealed class ReportOrganisationMessageValidator : AbstractValidator<ReportOrganisationMessage>
{
    public ReportOrganisationMessageValidator()
    {
        RuleFor(request => request.Id).NotEmpty().MaximumLength(100);
        RuleFor(request => request.Event).Must(what => OrganisationMessages.Events.Contains(what));
    }
}

public sealed class ReportOrganisationMessageHandler(OrganisationMessages messages) : IRequestHandler<ReportOrganisationMessage, bool>
{
    public async Task<bool> Handle(ReportOrganisationMessage request, CancellationToken ct)
    {
        await messages.ReportAsync(request.Id, request.Event, ct);
        return true;
    }
}
