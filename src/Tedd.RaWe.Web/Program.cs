using Tedd.RaWe.Web;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseRaWe();
Site.ConfigureServices(builder.Services);
var app = builder.Build();
Site.Configure(app);
app.Run();
