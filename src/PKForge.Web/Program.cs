using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using PKForge.Domain;
using PKForge.Engine;
using PKForge.Web;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<Editor>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");
builder.Services.AddSingleton<ISaveEngine>(_ => new SaveEngine());
builder.Services.AddSingleton<IGameDataService, GameDataService>();
builder.Services.AddSingleton<ILegalityService, LegalityService>();
builder.Services.AddSingleton<ILegalizerService>(_ => new LegalizerService());
await builder.Build().RunAsync();
