using CiscoTopology.Domain;
using Microsoft.EntityFrameworkCore;

namespace CiscoTopology.Infrastructure;

public sealed class NetworkDbContext(DbContextOptions<NetworkDbContext> options) : DbContext(options)
{
    public DbSet<NetworkDevice> Devices => Set<NetworkDevice>();
    public DbSet<NetworkInterface> Interfaces => Set<NetworkInterface>();
    public DbSet<TopologyLink> Links => Set<TopologyLink>();
    public DbSet<DiscoveryRun> DiscoveryRuns => Set<DiscoveryRun>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<NetworkDevice>().HasIndex(x => x.ManagementIp).IsUnique();
        modelBuilder.Entity<NetworkInterface>().HasOne(x => x.Device).WithMany(x => x.Interfaces).HasForeignKey(x => x.NetworkDeviceId);
        modelBuilder.Entity<DiscoveryRun>().Property(x => x.Name).HasMaxLength(200);
        modelBuilder.Entity<DiscoveryRun>().Property(x => x.IpAddress).HasMaxLength(64);
        modelBuilder.Entity<DiscoveryRun>().Property(x => x.Status).HasMaxLength(40);
        modelBuilder.Entity<DiscoveryRun>().Property(x => x.Stage).HasMaxLength(500);
        modelBuilder.Entity<DiscoveryRun>().HasIndex(x => x.CreatedAt);
        modelBuilder.Entity<DiscoveryRun>().HasIndex(x => new { x.OperationId, x.Revision }).IsUnique();
    }
}
