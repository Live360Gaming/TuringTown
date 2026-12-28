using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TuringTown.Services;
using TuringTown.Services.Ai;

namespace TuringTown.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class ConfigController(SeasonProvider seasons, IOptions<AiOptions> ai) : ControllerBase
{
    private readonly record struct ConfigResp(string Season, bool Ai);

    /// <summary>
    /// What the client needs before it loads any art: the season ("default" or "christmas"). <c>ai</c> says whether this
    /// server writes with a real model or offline; which model, where and with what key is never told.
    /// </summary>
    [HttpGet]
    public IActionResult Get() => Ok(new ConfigResp(seasons.Current.ToString().ToLowerInvariant(), ai.Value.Provider == AiProvider.Foundry));
}
