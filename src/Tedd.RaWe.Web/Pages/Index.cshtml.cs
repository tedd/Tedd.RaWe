using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Tedd.RaWe.Web.Pages;

public sealed class IndexModel : PageModel
{
    [BindProperty, Required, StringLength(80)]
    public string Name { get; set; } = "";

    public string? Greeting { get; private set; }

    public void OnPost()
    {
        if (ModelState.IsValid) Greeting = $"Hello, {Name}!";
    }
}
