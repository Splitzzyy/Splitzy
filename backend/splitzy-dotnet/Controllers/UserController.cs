using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using splitzy_dotnet.DTO;
using splitzy_dotnet.Extensions;
using splitzy_dotnet.Models;

namespace splitzy_dotnet.Controllers
{
    [Authorize]
    [EnableRateLimiting("per-user")]
    [ApiController]
    [Route("api/[controller]")]
    public class UserController : ControllerBase
    {
        private readonly SplitzyContext _context;
        private readonly ILogger<UserController> _logger;

        public UserController(SplitzyContext context, ILogger<UserController> logger)
        {
            _context = context;
            _logger = logger;
        }

        /// <summary>
        /// Retrieves the users the caller knows: the caller and everyone who shares a group with them.
        /// </summary>
        /// <remarks>Never the whole user table: that would expose every user's email address.</remarks>
        /// <param name="limit">Optional page size (at most 200). Without limit and offset, everyone is returned.</param>
        /// <param name="offset">Optional number of users to skip.</param>
        /// <returns>A list of users.</returns>
        [HttpGet("GetAllUsers")]
        [ProducesResponseType(typeof(List<LoginUserDTO>), 200)]
        [ProducesResponseType(500)]
        public async Task<ActionResult<List<LoginUserDTO>>> GetAll([FromQuery] int? limit = null, [FromQuery] int? offset = null)
        {
            int currentUserId = HttpContext.GetCurrentUserId();
            try
            {
                var myGroupIds = _context.GroupMembers
                    .Where(gm => gm.UserId == currentUserId)
                    .Select(gm => gm.GroupId);

                var users = await _context.Users
                    .Where(u => u.UserId == currentUserId ||
                                u.GroupMembers.Any(gm => myGroupIds.Contains(gm.GroupId)))
                    .OrderBy(u => u.UserId)
                    .Page(limit, offset)
                    .Select(u => new LoginUserDTO
                    {
                        Name = u.Name,
                        Email = u.Email,
                        CreatedAt = u.CreatedAt
                    })
                    .ToListAsync();

                return Ok(users);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while retrieving users");
                return StatusCode(500, "An error occurred while retrieving users.");
            }
        }

        /// <summary>
        /// Retrieves group and expense summary for a specific user.
        /// </summary>
        /// <returns>User's group and expense summary.</returns>
        [HttpGet("summary")]
        [ProducesResponseType(typeof(UserGroupExpenseDTO), 200)]
        [ProducesResponseType(404)]
        [ProducesResponseType(500)]
        public async Task<ActionResult<UserGroupExpenseDTO>> GetUserGroupSummary()
        {
            int currentUserId = HttpContext.GetCurrentUserId();
            try
            {
                var user = await _context.Users.FindAsync(currentUserId);
                if (user == null)
                {
                    _logger.LogError(
                       "User not found while fetching group summary. UserId={UserId}",
                       currentUserId);
                    return NotFound($"User with ID {currentUserId} not found.");
                }

                var groups = await _context.GroupMembers
                    .Where(gm => gm.UserId == currentUserId)
                    .Include(gm => gm.Group)
                    .Select(gm => new UserGroupInfo
                    {
                        GroupId = gm.GroupId,
                        GroupName = gm.Group.Name,
                        JoinedAt = gm.JoinedAt
                    }).ToListAsync();

                // What the user paid themselves, also as one of several payers
                var totalPaid = await _context.ExpensePayers
                    .Where(p => p.UserId == currentUserId)
                    .SumAsync(p => (decimal?)p.PaidAmount) ?? 0;

                var result = new UserGroupExpenseDTO
                {
                    UserId = user.UserId,
                    UserName = user.Name,
                    Groups = groups,
                    TotalPaid = totalPaid
                };

                return Ok(result);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error occurred while retrieving the user summary");
                return StatusCode(500, "An error occurred while retrieving the summary.");
            }
        }
    }
}
