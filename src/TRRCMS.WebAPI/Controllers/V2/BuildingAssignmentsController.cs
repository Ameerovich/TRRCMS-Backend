using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TRRCMS.Application.BuildingAssignments.Dtos;
using TRRCMS.Application.BuildingAssignments.Queries.GetAvailableFieldCollectors;
using TRRCMS.Application.BuildingAssignments.Queries.GetPropertyUnitsForRevisit;
using TRRCMS.Application.Common.Models;

namespace TRRCMS.WebAPI.Controllers.V2;

/// <summary>
/// Building assignments v2 — list endpoints wrapped in ListResponse.
/// </summary>
[Route("api/v2/[controller]")]
[ApiController]
[Authorize]
[Produces("application/json")]
public class BuildingAssignmentsController : ControllerBase
{
    private readonly IMediator _mediator;

    public BuildingAssignmentsController(IMediator mediator) => _mediator = mediator;

    /// <summary>
    /// Get property units for revisit selection.
    /// </summary>
    [HttpGet("buildings/{buildingId:guid}/property-units")]
    [Authorize(Policy = "CanViewAllBuildings")]
    [ProducesResponseType(typeof(ListResponse<PropertyUnitForRevisitDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ListResponse<PropertyUnitForRevisitDto>>> GetPropertyUnitsForRevisit(
        Guid buildingId,
        [FromQuery] bool onlyWithCompletedSurveys = false,
        CancellationToken cancellationToken = default)
    {
        var query = new GetPropertyUnitsForRevisitQuery
        {
            BuildingId = buildingId,
            OnlyWithCompletedSurveys = onlyWithCompletedSurveys
        };

        var result = await _mediator.Send(query, cancellationToken);
        return Ok(ListResponse<PropertyUnitForRevisitDto>.From(result));
    }

    /// <summary>
    /// Get available field collectors for assignment, page by page.
    /// </summary>
    /// <remarks>
    /// Without <c>pageSize</c> every matching collector is returned in one page.
    /// Filters and search apply to all collectors, not only to the requested page.
    /// </remarks>
    /// <param name="isAvailable">Only available (true) or unavailable (false) collectors</param>
    /// <param name="teamName">Part of the team name</param>
    /// <param name="searchTerm">Part of the name, username or tablet id</param>
    /// <param name="hasAssignedTablet">Only collectors with (true) or without (false) a tablet</param>
    /// <param name="sortByWorkloadAscending">Least busy first (default) or busiest first</param>
    /// <param name="page">Page number, starting at 1</param>
    /// <param name="pageSize">Collectors per page, 1 to 100</param>
    /// <param name="cancellationToken">Cancellation token</param>
    [HttpGet("field-collectors")]
    [Authorize(Policy = "CanAssignBuildings")]
    [ProducesResponseType(typeof(PagedResult<AvailableFieldCollectorDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<AvailableFieldCollectorDto>>> GetAvailableFieldCollectors(
        [FromQuery] bool? isAvailable,
        [FromQuery] string? teamName,
        [FromQuery] string? searchTerm,
        [FromQuery] bool? hasAssignedTablet,
        [FromQuery] bool sortByWorkloadAscending = true,
        [FromQuery] int? page = null,
        [FromQuery] int? pageSize = null,
        CancellationToken cancellationToken = default)
    {
        var query = new GetAvailableFieldCollectorsQuery
        {
            IsAvailable = isAvailable,
            TeamName = teamName,
            SearchTerm = searchTerm,
            HasAssignedTablet = hasAssignedTablet,
            SortByWorkloadAscending = sortByWorkloadAscending,
            PageNumber = page,
            PageSize = pageSize
        };

        var result = await _mediator.Send(query, cancellationToken);
        return Ok(result);
    }
}
