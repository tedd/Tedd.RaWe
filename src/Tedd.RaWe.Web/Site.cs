using Microsoft.AspNetCore.Mvc;

namespace Tedd.RaWe.Web;

public static class Site
{
    public static void ConfigureServices(IServiceCollection services)
    {
        services.AddRazorPages();
        services.AddControllers();
    }

    public static void Configure(WebApplication app)
    {
        app.UseStaticFiles();
        app.MapRazorPages();
        app.MapControllers();
        app.MapGet("/health", () => Results.Ok(new { ready = true }));
    }
}

[ApiController]
[Route("api/greetings")]
public sealed class GreetingsController : ControllerBase
{
    [HttpGet("{name}")]
    public IActionResult Get(string name) => Ok(new { greeting = $"Hello, {name}!" });
}
