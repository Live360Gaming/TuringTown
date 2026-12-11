using Microsoft.AspNetCore.Mvc;
using TuringTown.Services.Speech;

namespace TuringTown.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class SpeechController(SpeechClips clips) : ControllerBase
{
    /// <summary>A clip read aloud (see <see cref="ISpeechSynthesizer"/>), for the TV to play.</summary>
    [HttpGet("{id:regex(^[[0-9a-f]]{{32}}$)}")]
    public IActionResult Get(string id) => clips.Get(id) is { } mp3 ? File(mp3, "audio/mpeg") : NotFound();
}
