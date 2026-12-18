// Requests: an ASP.NET Core app with EF Core on SQLite for the Requests window (M73). GET /orders lists the orders and
// then asks for each order's customer on its own (the same query once per row: an N+1); /orders/{id} runs one query;
// POST /orders inserts one; /slow takes over a second; /fail throws. EF Core logs its commands' parameter values
// (EnableSensitiveDataLogging). Once it listens it writes "Requests <pid> started <url>", for the tests, which start
// it with --urls http://127.0.0.1:0.
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
// The console says where it listens (for the IDE's Run) and little else; EventSource carries EF Core's commands.
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole();
builder.Logging.AddFilter<Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider>("Microsoft", LogLevel.Warning);
builder.Logging.AddFilter<Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider>("Microsoft.Hosting.Lifetime", LogLevel.Information);
builder.Logging.AddEventSourceLogger();

// A shared in-memory database, kept alive by this connection while the app runs.
var name = "requests-" + Environment.ProcessId;
using var keepAlive = new SqliteConnection($"Data Source={name};Mode=Memory;Cache=Shared");
keepAlive.Open();
builder.Services.AddDbContext<Shop>(options => options.UseSqlite($"Data Source={name};Mode=Memory;Cache=Shared").EnableSensitiveDataLogging());

var app = builder.Build();
using (var scope = app.Services.CreateScope())
{
    var setup = scope.ServiceProvider.GetRequiredService<Shop>();
    setup.Database.EnsureCreated();
    var customers = Enumerable.Range(1, 6).Select(i => new Customer { Name = "Customer " + i }).ToList();
    setup.Customers.AddRange(customers);
    setup.Orders.AddRange(Enumerable.Range(1, 6).Select(i => new Order { Customer = customers[i - 1], Total = i * 10 }));
    setup.SaveChanges();
}

app.MapGet("/orders", async (Shop shop) =>
{
    var orders = await shop.Orders.AsNoTracking().OrderBy(o => o.Id).ToListAsync();
    var rows = new List<object>();
    foreach (var order in orders)
    {
        // [n+1] one query per order
        var customer = await shop.Customers.AsNoTracking().Where(c => c.Id == order.CustomerId).Select(c => c.Name).SingleAsync();
        rows.Add(new { order.Id, order.Total, customer });
    }

    return rows;
});

app.MapGet("/orders/{id:int}", async (int id, Shop shop) =>
    await shop.Orders.AsNoTracking().Where(o => o.Id == id).Select(o => new { o.Id, o.Total, Customer = o.Customer!.Name }).SingleOrDefaultAsync() is { } order
        ? Results.Ok(order)
        : Results.NotFound());

app.MapPost("/orders", async (Shop shop) =>
{
    var order = new Order { CustomerId = 1, Total = 99 };
    shop.Orders.Add(order);
    await shop.SaveChangesAsync();
    return Results.Created("/orders/" + order.Id, new { order.Id });
});

app.MapGet("/slow", async (Shop shop) =>
{
    await Task.Delay(1100);
    return await shop.Orders.CountAsync();
});

app.MapGet("/fail", string () => throw new InvalidOperationException("The order could not be found."));

await app.StartAsync();
Console.WriteLine($"Requests {Environment.ProcessId} started {app.Urls.First()}");
await app.WaitForShutdownAsync();

internal sealed class Customer
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}

internal sealed class Order
{
    public int Id { get; set; }

    public int CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public int Total { get; set; }
}

internal sealed class Shop(DbContextOptions<Shop> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<Order> Orders => Set<Order>();
}
