using CiscoTopology.Application;
using CiscoTopology.Infrastructure;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers();
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddSingleton<ITopologyQuery, EmptyTopologyQuery>();
builder.Services.AddCors(options => options.AddPolicy("ReactClient", policy => policy.WithOrigins("http://localhost:5173").AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<NetworkDbContext>>();
    using var database = factory.CreateDbContext();
    database.Database.EnsureCreated();
    database.Database.ExecuteSqlRaw("IF COL_LENGTH('DiscoveryRuns', 'OperationId') IS NULL ALTER TABLE DiscoveryRuns ADD OperationId uniqueidentifier NULL;");
    database.Database.ExecuteSqlRaw("UPDATE DiscoveryRuns SET OperationId = Id WHERE OperationId IS NULL;");
    database.Database.ExecuteSqlRaw("IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('DiscoveryRuns') AND name = 'OperationId' AND is_nullable = 1) ALTER TABLE DiscoveryRuns ALTER COLUMN OperationId uniqueidentifier NOT NULL;");
    database.Database.ExecuteSqlRaw("IF COL_LENGTH('DiscoveryRuns', 'Revision') IS NULL ALTER TABLE DiscoveryRuns ADD Revision int NOT NULL CONSTRAINT DF_DiscoveryRuns_Revision DEFAULT 1;");
    database.Database.ExecuteSqlRaw("IF COL_LENGTH('DiscoveryRuns', 'Port') IS NULL ALTER TABLE DiscoveryRuns ADD Port int NOT NULL CONSTRAINT DF_DiscoveryRuns_Port DEFAULT 22;");
    database.Database.ExecuteSqlRaw("IF COL_LENGTH('DiscoveryRuns', 'MaxDepth') IS NULL ALTER TABLE DiscoveryRuns ADD MaxDepth int NOT NULL CONSTRAINT DF_DiscoveryRuns_MaxDepth DEFAULT 5;");
    database.Database.ExecuteSqlRaw("IF COL_LENGTH('DiscoveryRuns', 'DiscoveryProtocol') IS NULL ALTER TABLE DiscoveryRuns ADD DiscoveryProtocol nvarchar(max) NOT NULL CONSTRAINT DF_DiscoveryRuns_Protocol DEFAULT 'both';");
    database.Database.ExecuteSqlRaw("IF COL_LENGTH('DiscoveryRuns', 'ProtectedUsername') IS NULL ALTER TABLE DiscoveryRuns ADD ProtectedUsername nvarchar(max) NULL;");
    database.Database.ExecuteSqlRaw("IF COL_LENGTH('DiscoveryRuns', 'ProtectedPassword') IS NULL ALTER TABLE DiscoveryRuns ADD ProtectedPassword nvarchar(max) NULL;");
    database.Database.ExecuteSqlRaw("IF COL_LENGTH('DiscoveryRuns', 'ProtectedEnablePassword') IS NULL ALTER TABLE DiscoveryRuns ADD ProtectedEnablePassword nvarchar(max) NULL;");
    database.Database.ExecuteSqlRaw("IF COL_LENGTH('DiscoveryRuns', 'ProtectedCredentialProfiles') IS NULL ALTER TABLE DiscoveryRuns ADD ProtectedCredentialProfiles nvarchar(max) NULL;");
    database.Database.ExecuteSqlRaw("IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_DiscoveryRuns_OperationId_Revision') EXEC('CREATE UNIQUE INDEX IX_DiscoveryRuns_OperationId_Revision ON DiscoveryRuns(OperationId, Revision)');");
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseCors("ReactClient");

app.UseAuthorization();

app.MapControllers();

app.Run();
