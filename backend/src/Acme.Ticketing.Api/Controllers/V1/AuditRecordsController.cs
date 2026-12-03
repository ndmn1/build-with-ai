using Acme.Ticketing.Api.Contracts.AuditRecords;
using Acme.Ticketing.Api.Infrastructure;
using Acme.Ticketing.Api.Mapping;
using Acme.Ticketing.Application.Audit;
using Acme.Ticketing.Application.Identity;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Acme.Ticketing.Api.Controllers.V1;

/// <summary>
/// The caller's organizer's audit trail, read-only (FR-127, contracts/audit-records-api.md). Records are written
/// only by the service, as part of the change they describe; there is no create, update or delete operation.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/audit-records")]
public sealed class AuditRecordsController(IAuditRecordService auditRecords) : ControllerBase
{
    /// <summary>
    /// Lists audit records, newest first: paged and filtered. Paging is returned in <c>meta</c>. Item types are
    /// <c>event</c>, <c>venue</c> and <c>ticket-type</c>; actions are <c>{itemType}.created</c>, <c>.updated</c> and <c>.deleted</c>.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = Permissions.AuditRead)]
    [AllowedQueryParameters("page", "pageSize", "itemType", "itemId", "actorId", "action", "occurredFrom", "occurredTo")]
    [ProducesResponseType<Envelope<IReadOnlyList<AuditRecordResponse>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] ListAuditRecordsRequest request, CancellationToken cancellationToken) =>
        Ok(await auditRecords.ListAsync(request.ToQuery(), cancellationToken));
}
