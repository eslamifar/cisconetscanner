using System.Net;
using CiscoTopology.Application;
using Microsoft.AspNetCore.Mvc;

namespace CiscoTopology.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class TopologyController(ITopologyQuery topologyQuery, IDiscoveryJobService discoveryJobs) : ControllerBase
{
    [HttpGet]
    public ActionResult<TopologySnapshot> Get() => Ok(topologyQuery.GetCurrent());

    [HttpPost("discover")]
    public ActionResult<DiscoveryJobResult> StartDiscovery([FromBody] StartDiscoveryRequest request)
    {
        if (!IPAddress.TryParse(request.IpAddress, out _))
            return BadRequest(new { message = "A valid IP address is required." });
        if (request.Port is < 1 or > 65535)
            return BadRequest(new { message = "SSH port must be between 1 and 65535." });
        if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrEmpty(request.Password))
            return BadRequest(new { message = "Username and password are required." });

        var credentials = request.Credentials?.Where(x => !string.IsNullOrWhiteSpace(x.Username) && !string.IsNullOrEmpty(x.Password))
            .Select(x => new DiscoveryCredential(x.Username.Trim(), x.Password, x.EnablePassword)).ToList() ?? [];
        var primary = credentials.FirstOrDefault() ?? new DiscoveryCredential(request.Username, request.Password, request.EnablePassword);
        var job = discoveryJobs.Start(new StartDiscoveryCommand(
            request.Name, request.IpAddress.Trim(), request.Port, primary.Username.Trim(), primary.Password, primary.EnablePassword,
            Math.Clamp(request.MaxDepth, 1, 20), NormalizeProtocol(request.DiscoveryProtocol), credentials.Skip(1).ToList()));
        return AcceptedAtAction(nameof(GetDiscovery), new { jobId = job.JobId }, job);
    }

    [HttpGet("discover/{jobId:guid}")]
    public ActionResult<DiscoveryJobResult> GetDiscovery(Guid jobId)
    {
        var job = discoveryJobs.Get(jobId);
        return job is null ? NotFound(new { message = "Discovery job was not found." }) : Ok(job);
    }

    [HttpGet("discover")]
    public ActionResult<IReadOnlyCollection<DiscoveryJobSummary>> ListDiscoveries() => Ok(discoveryJobs.List());

    [HttpPatch("discover/{jobId:guid}")]
    public ActionResult<DiscoveryJobResult> RenameDiscovery(Guid jobId, [FromBody] RenameDiscoveryRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 200)
            return BadRequest(new { message = "Name is required and must not exceed 200 characters." });
        var result = discoveryJobs.Rename(jobId, request.Name);
        return result is null ? NotFound(new { message = "Discovery job was not found." }) : Ok(result);
    }

    [HttpDelete("discover/{jobId:guid}")]
    public IActionResult DeleteDiscovery(Guid jobId)
    {
        var existing = discoveryJobs.Get(jobId);
        if (existing is null) return NotFound(new { message = "Discovery job was not found." });
        if (existing.Status is not ("completed" or "failed" or "credentials_required"))
            return Conflict(new { message = "A running discovery cannot be deleted." });
        return discoveryJobs.Delete(jobId) ? NoContent() : Conflict(new { message = "This operation has a running revision and cannot be deleted." });
    }

    [HttpPost("discover/{jobId:guid}/rerun")]
    public ActionResult<DiscoveryJobResult> RerunDiscovery(Guid jobId)
    {
        if (discoveryJobs.Get(jobId) is null) return NotFound(new { message = "Discovery job was not found." });
        var result = discoveryJobs.Rerun(jobId);
        return result is null
            ? Conflict(new { message = "Stored credentials are unavailable. Start a new discovery once to enable direct reruns." })
            : AcceptedAtAction(nameof(GetDiscovery), new { jobId = result.JobId }, result);
    }

    [HttpGet("discover/{jobId:guid}/revisions")]
    public ActionResult<IReadOnlyCollection<DiscoveryJobSummary>> GetRevisions(Guid jobId) => Ok(discoveryJobs.Revisions(jobId));

    private static string NormalizeProtocol(string? protocol) => protocol?.ToLowerInvariant() is "cdp" or "lldp" ? protocol.ToLowerInvariant() : "both";
}

public sealed record StartDiscoveryRequest(string Name, string IpAddress, int Port, string Username, string Password, string? EnablePassword, int MaxDepth, string? DiscoveryProtocol, IReadOnlyCollection<DiscoveryCredentialRequest>? Credentials);
public sealed record DiscoveryCredentialRequest(string Username, string Password, string? EnablePassword);
public sealed record RenameDiscoveryRequest(string Name);
