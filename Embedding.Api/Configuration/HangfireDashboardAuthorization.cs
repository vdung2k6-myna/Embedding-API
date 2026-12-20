using Hangfire.Dashboard;

namespace Embedding.Api.Configuration;

/// <summary>
/// Authorization filter for Hangfire Dashboard that allows all requests.
/// Use only in development or with external authentication (e.g., reverse proxy).
/// </summary>
public class AllowAllDashboardAuthorizationFilter : IDashboardAuthorizationFilter
{
    public bool Authorize(DashboardContext context) => true;
}

/// <summary>
/// Production authorization filter for Hangfire Dashboard.
/// Requires authentication and authorization checks.
/// </summary>
public class HangfireDashboardAuthorizationFilter : IDashboardAuthorizationFilter
{
    public bool Authorize(DashboardContext context)
    {
        var httpContext = context.GetHttpContext();

        // Check if user is authenticated
        if (!httpContext.User.Identity?.IsAuthenticated ?? true)
        {
            return false;
        }

        // Check if user has admin role
        // Configure this role in your authentication system
        if (!httpContext.User.IsInRole("Admin") &&
            !httpContext.User.IsInRole("HangfireAdmin"))
        {
            return false;
        }

        return true;
    }
}

/// <summary>
/// IP-based authorization filter for Hangfire Dashboard.
/// Allows access only from specific IP addresses or ranges.
/// </summary>
public class IpBasedDashboardAuthorizationFilter : IDashboardAuthorizationFilter
{
    private readonly string[] _allowedIps;

    public IpBasedDashboardAuthorizationFilter(params string[] allowedIps)
    {
        _allowedIps = allowedIps ?? Array.Empty<string>();
    }

    public bool Authorize(DashboardContext context)
    {
        var httpContext = context.GetHttpContext();
        var remoteIp = httpContext.Connection.RemoteIpAddress?.ToString();

        if (string.IsNullOrEmpty(remoteIp))
        {
            return false;
        }

        return _allowedIps.Contains(remoteIp) ||
               _allowedIps.Any(allowed =>
                   allowed.Contains('/') &&
                   IsIpInRange(remoteIp, allowed));
    }

    private static bool IsIpInRange(string ipAddress, string cidrRange)
    {
        // Simple CIDR check for IPv4
        if (!cidrRange.Contains('/'))
            return false;

        var parts = cidrRange.Split('/');
        if (parts.Length != 2)
            return false;

        var baseIp = parts[0];
        if (!int.TryParse(parts[1], out var prefixLength))
            return false;

        try
        {
            var ip = System.Net.IPAddress.Parse(ipAddress).GetAddressBytes();
            var baseAddress = System.Net.IPAddress.Parse(baseIp).GetAddressBytes();

            if (ip.Length != baseAddress.Length)
                return false;

            var maskLength = prefixLength;
            var mask = new byte[ip.Length];
            for (int i = 0; i < mask.Length; i++)
            {
                if (maskLength >= 8)
                {
                    mask[i] = 255;
                    maskLength -= 8;
                }
                else if (maskLength > 0)
                {
                    mask[i] = (byte)(256 - (1 << (8 - maskLength)));
                    maskLength = 0;
                }
            }

            for (int i = 0; i < ip.Length; i++)
            {
                if ((ip[i] & mask[i]) != (baseAddress[i] & mask[i]))
                    return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }
}
