using MediatR;
using TRRCMS.Application.BuildingAssignments.Dtos;
using TRRCMS.Application.Common.Interfaces;
using TRRCMS.Application.Common.Models;
using TRRCMS.Domain.Enums;

namespace TRRCMS.Application.BuildingAssignments.Queries.GetAvailableFieldCollectors;

/// <summary>
/// Handler for GetAvailableFieldCollectorsQuery.
/// </summary>
public class GetAvailableFieldCollectorsQueryHandler 
    : IRequestHandler<GetAvailableFieldCollectorsQuery, PagedResult<AvailableFieldCollectorDto>>
{
    private readonly IUnitOfWork _unitOfWork;

    public GetAvailableFieldCollectorsQueryHandler(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
    }

    public async Task<PagedResult<AvailableFieldCollectorDto>> Handle(
        GetAvailableFieldCollectorsQuery request, 
        CancellationToken cancellationToken)
    {
        // Get all field collectors
        var fieldCollectors = await _unitOfWork.Users.GetFieldCollectorsAsync(
            activeOnly: true, 
            cancellationToken: cancellationToken);

        // Apply filters
        var filtered = fieldCollectors.AsEnumerable();

        // Filter by availability
        if (request.IsAvailable.HasValue)
        {
            filtered = filtered.Where(u => u.IsAvailable == request.IsAvailable.Value);
        }

        // Filter by team
        if (!string.IsNullOrWhiteSpace(request.TeamName))
        {
            filtered = filtered.Where(u => 
                u.TeamName != null && 
                u.TeamName.Contains(request.TeamName, StringComparison.OrdinalIgnoreCase));
        }

        // Filter by search term (name or device ID)
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            filtered = filtered.Where(u =>
                u.FullNameArabic.Contains(request.SearchTerm, StringComparison.OrdinalIgnoreCase) ||
                (u.FullNameEnglish?.Contains(request.SearchTerm, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (u.AssignedTabletId?.Contains(request.SearchTerm, StringComparison.OrdinalIgnoreCase) ?? false) ||
                u.Username.Contains(request.SearchTerm, StringComparison.OrdinalIgnoreCase));
        }

        // Filter by tablet assignment
        if (request.HasAssignedTablet.HasValue)
        {
            if (request.HasAssignedTablet.Value)
            {
                filtered = filtered.Where(u => !string.IsNullOrEmpty(u.AssignedTabletId));
            }
            else
            {
                filtered = filtered.Where(u => string.IsNullOrEmpty(u.AssignedTabletId));
            }
        }

        var workloads = await _unitOfWork.BuildingAssignments.GetFieldCollectorWorkloadsAsync(cancellationToken);

        var collectors = filtered.Select(collector =>
        {
            var workload = workloads.GetValueOrDefault(collector.Id);
            return new AvailableFieldCollectorDto
            {
                Id = collector.Id,
                Username = collector.Username,
                FullNameArabic = collector.FullNameArabic,
                FullNameEnglish = collector.FullNameEnglish,
                AssignedTabletId = collector.AssignedTabletId,
                TeamName = collector.TeamName,
                IsAvailable = collector.IsAvailable,
                ActiveAssignments = workload?.ActiveAssignments ?? 0,
                PendingTransferCount = workload?.PendingTransfer ?? 0,
                TotalPropertyUnitsAssigned = workload?.TotalPropertyUnits ?? 0
            };
        });

        // Many collectors share the same workload: name and id keep the pages stable
        var sorted = (request.SortByWorkloadAscending
                ? collectors.OrderBy(c => c.ActiveAssignments)
                : collectors.OrderByDescending(c => c.ActiveAssignments))
            .ThenBy(c => c.FullNameArabic, StringComparer.Ordinal)
            .ThenBy(c => c.Id)
            .ToList();

        if (request.PageSize is null)
            return new PagedResult<AvailableFieldCollectorDto>(sorted, sorted.Count, 1, Math.Max(sorted.Count, 1));

        var pageSize = PagedQuery.ClampPageSize(request.PageSize.Value);
        var pageNumber = PagedQuery.ClampPageNumber(request.PageNumber ?? 1);
        var page = sorted.Skip((pageNumber - 1) * pageSize).Take(pageSize).ToList();

        return new PagedResult<AvailableFieldCollectorDto>(page, sorted.Count, pageNumber, pageSize);
    }
}
