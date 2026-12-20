using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;
using MiniMes.Web.Equipment;
using MiniMes.Web.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorPages();
builder.Services.AddDbContext<MesDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("Mes")));

// Scoped means one object per request. CurrentUser reads the role cookie through the accessor.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<LotService>();
builder.Services.AddScoped<ReportingService>();
builder.Services.AddScoped<MasterDataService>();
builder.Services.AddScoped<EquipmentService>();

// Task 06, the simulated machine (R13, R14). Singleton means one object for the whole app: the
// queues and the simulator's settings must be the same for every request and both background
// services. The second line hands out that same gateway object when someone asks for the interface.
builder.Services.Configure<SimulatorOptions>(builder.Configuration.GetSection(SimulatorOptions.SectionName));
builder.Services.AddSingleton<SimulatedEquipmentGateway>();
builder.Services.AddSingleton<IEquipmentGateway>(services => services.GetRequiredService<SimulatedEquipmentGateway>());
builder.Services.AddSingleton<SimulatorState>();

// Hosted services start with the app and stop with it.
builder.Services.AddHostedService<EquipmentSimulator>();
builder.Services.AddHostedService<EquipmentMessageHandler>();

// Task 07, MCP (PLAN.md section 10): the AI assistant's tools, resource and prompt, found by their
// attributes ([McpServerToolType] etc.) in this project. The HTTP transport is the "Streamable HTTP"
// one: the AI client POSTs JSON-RPC messages to /mcp. It is stateless by default in SDK 2.5.0: each
// request stands alone, with no session to remember.
builder.Services.AddMcpServer()
    .WithHttpTransport()
    .WithToolsFromAssembly()
    .WithResourcesFromAssembly()
    .WithPromptsFromAssembly();

var app = builder.Build();

// Bring the database up to date, then add the demo data if it is empty. This must stay after
// Build(): "dotnet ef" runs this file only up to Build(), so it never migrates or seeds by accident.
// MesDbContext is scoped (one per request) and there is no request yet, so make a scope by hand.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<MesDbContext>();
    await db.Database.MigrateAsync();
    await SeedData.SeedAsync(db, SeedData.SeedDateFor(DateTime.Now));
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

// No UseHttpsRedirection: the demo runs only on http://localhost:5080 (see PLAN.md section 2),
// and with no HTTPS port configured the redirect middleware would just log a warning.

app.UseRouting();

app.UseAuthorization();

app.MapStaticAssets();
app.MapRazorPages()
   .WithStaticAssets();

// Task 07: the MCP endpoint, e.g. http://localhost:5080/mcp.
app.MapMcp("/mcp");

app.Run();

// Program.cs has no class of its own: the compiler makes one, named Program, from the statements
// above. "partial" lets this declaration merge with that generated class, and "public" makes it
// visible to the test project, which starts the whole app with WebApplicationFactory<Program>.
// Since .NET 10 the web SDK generates this same line itself (analyzer ASP0027, severity Information,
// suggests removing it). It stays because decision Q25 asks for it, so the reason is visible here.
public partial class Program
{
}
