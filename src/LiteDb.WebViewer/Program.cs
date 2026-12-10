using LiteDb.WebViewer;
using LiteDb.WebViewer.Services;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.FluentUI.AspNetCore.Components;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// Standalone WebAssembly: Fluent UI services must be singletons.
builder.Services.AddFluentUIComponents(options => options.ServiceLifetime = ServiceLifetime.Singleton);

builder.Services.AddSingleton<ThemeState>();
builder.Services.AddSingleton<BrowserInterop>();
builder.Services.AddSingleton<DatabaseSession>();
builder.Services.AddSingleton<StudioWorkspace>();

await builder.Build().RunAsync();
