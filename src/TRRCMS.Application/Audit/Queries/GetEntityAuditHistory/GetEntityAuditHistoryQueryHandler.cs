using AutoMapper;
using MediatR;
using TRRCMS.Application.Audit;
using TRRCMS.Application.Audit.Dtos;
using TRRCMS.Application.Common.Exceptions;
using TRRCMS.Application.Common.Interfaces;

namespace TRRCMS.Application.Audit.Queries.GetEntityAuditHistory;

public class GetEntityAuditHistoryQueryHandler : IRequestHandler<GetEntityAuditHistoryQuery, List<AuditLogDetailDto>>
{
    private readonly IAuditService _auditService;
    private readonly IMapper _mapper;
    private readonly IAuditValueDisplayService _valueDisplay;
    private readonly IConflictDecisionReader _conflictDecisions;

    public GetEntityAuditHistoryQueryHandler(
        IAuditService auditService, IMapper mapper, IAuditValueDisplayService valueDisplay,
        IConflictDecisionReader conflictDecisions)
    {
        _auditService = auditService;
        _mapper = mapper;
        _valueDisplay = valueDisplay;
        _conflictDecisions = conflictDecisions;
    }

    public async Task<List<AuditLogDetailDto>> Handle(GetEntityAuditHistoryQuery request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.EntityType))
            throw new ValidationException("EntityType is required.");

        var logs = await _auditService.GetEntityHistoryAsync(
            entityType: request.EntityType,
            entityId: request.EntityId,
            cancellationToken: cancellationToken);

        var dtos = _mapper.Map<List<AuditLogDetailDto>>(logs);
        var decisions = await _conflictDecisions.GetForEntriesAsync(logs, cancellationToken);
        foreach (var dto in dtos)
        {
            dto.Changes = AuditChangeBuilder.Build(dto.OldValues, dto.NewValues);
            dto.ConflictDecision = decisions.GetValueOrDefault(dto.Id);
        }
        await _valueDisplay.FillAsync(dtos.SelectMany(d => d.Changes.Select(c => (d.EntityType, c))), cancellationToken);

        return dtos;
    }
}
