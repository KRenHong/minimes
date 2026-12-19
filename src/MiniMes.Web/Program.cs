using Microsoft.EntityFrameworkCore;
using MiniMes.Web.Data;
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

app.Run();
