using System.Net;
using Microsoft.Extensions.Configuration;

namespace ServicoPalavra.Application.Common;

public enum MaintenanceMode { Closed, Restricted, Open, OperatorNetwork }

public sealed record MaintenanceSettings(MaintenanceMode Mode, Guid OperatorUserId, IPAddress? OperatorAddress)
{
    public static MaintenanceSettings Read(IConfiguration configuration, bool requireProxy = false)
    {
        var mode = configuration["Maintenance:Mode"] switch
        {
            "open" => MaintenanceMode.Open,
            "operator-network" => MaintenanceMode.OperatorNetwork,
            "restricted" => MaintenanceMode.Restricted,
            _ => MaintenanceMode.Closed
        };
        if (mode == MaintenanceMode.Open && (!requireProxy || configuration["TrustedClientIdentity:Mode"] == "required"))
            return new(mode, Guid.Empty, null);

        if (mode is (MaintenanceMode.Restricted or MaintenanceMode.OperatorNetwork)
            && configuration["TrustedClientIdentity:Mode"] == "required"
            && Guid.TryParse(configuration["Maintenance:OperatorUserId"], out var userId) && userId != Guid.Empty
            && IPAddress.TryParse(configuration["Maintenance:OperatorIp"], out var address)
            && !configuration["Maintenance:OperatorIp"]!.Contains('%'))
            return new(mode, userId, address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);

        return new(MaintenanceMode.Closed, Guid.Empty, null);
    }
}
