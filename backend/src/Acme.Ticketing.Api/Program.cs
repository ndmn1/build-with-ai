using Acme.Ticketing.Api;
using Acme.Ticketing.Application;
using Acme.Ticketing.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.AddApi();

var app = builder.Build();
app.UseApi();
app.Run();

public partial class Program;
