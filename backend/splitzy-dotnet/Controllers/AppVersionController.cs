using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using splitzy_dotnet.Extensions;

namespace splitzy_dotnet.Controllers
{
    [AllowAnonymous]
    [EnableRateLimiting("global")]
    [ApiController]
    [Route("api/[controller]")]
    public class AppVersionController : ControllerBase
    {
        private readonly IConfiguration _config;

        public AppVersionController(IConfiguration config)
        {
            _config = config;
        }

        /// <summary>
        /// Minimum Android versionCode the API accepts; 0 means no update is required.
        /// Reachable from every app version, also while older versions are blocked.
        /// </summary>
        [HttpGet("android")]
        [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
        [ProducesResponseType(200)]
        public IActionResult Android() =>
            Ok(new { minimumVersionCode = AndroidVersionGate.Minimum(_config) });
    }
}
