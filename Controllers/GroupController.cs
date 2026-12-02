using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using simpleShare_backend.Common;
using simpleShare_backend.Common.Extensions;
using simpleShare_backend.Contracts.Balances;
using simpleShare_backend.Contracts.Group;
using simpleShare_backend.Services;

namespace simpleShare_backend.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
public class GroupController(IGroupService service) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> CreateGroupAsync([FromBody] CreateGroupRequest request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (userIdStr is not null && Guid.TryParse(userIdStr, out Guid userId))
        {
            var response = await service.CreateGroupAsync(request, userId);
            return Ok(response);
        }

        return BadRequest("User not found");
    }

    [HttpPut]
    public async Task<IActionResult> UpdateGroupAsync([FromBody] UpdateGroupRequest request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var response = await service.UpdateGroupAsync(request, User.GetUserId());
        return Ok(response);
    }

    [HttpGet("{groupId}")]
    public async Task<IActionResult> GetGroupByIdAsync([FromRoute] Guid groupId)
    {
        var response = await service.GetGroupAsync(groupId, User.GetUserId());
        return Ok(response);
    }

    [Authorize]
    [HttpGet]
    public async Task<PageResponse<GroupResponse>> GetMyGroupsAsync(
        [FromQuery] int skip,
        [FromQuery] int take,
        [FromQuery] string? query = ""
    )
    {
        return await service.GetMyGroupsAsync(skip, take, User.GetUserId(), query);
    }

    [Authorize]
    [HttpGet("recent")]
    public async Task<List<GroupResponse>> GetRecentGroupsAsync([FromQuery] int take = 3)
    {
        return await service.GetRecentGroupsAsync(User.GetUserId(), take);
    }

    [HttpDelete("{groupId}")]
    public async Task<IActionResult> DeleteGroupAsync([FromRoute] Guid groupId)
    {
        var response = await service.DeleteGroupAsync(groupId, User.GetUserId());
        return Ok(response);
    }

    [HttpPost("{groupId}/restore")]
    public async Task<IActionResult> RestoreGroupAsync([FromRoute] Guid groupId)
    {
        var response = await service.RestoreGroupAsync(groupId);
        return Ok(response);
    }

    [HttpGet]
    [Route("{groupId}/balances")]
    public async Task<BalanceResponse> GetGroupBalanceAsync([FromRoute] Guid groupId)
    {
        return await service.GetGroupBalancesAsync(groupId, User.GetUserId());
    }

    [HttpGet]
    [Route("{groupId}/overview")]
    public async Task<GroupOverviewResponse> GetGroupOverview([FromRoute] Guid groupId)
    {
        return await service.GetGroupOverviewAsync(groupId, User.GetUserId());
    }
}
