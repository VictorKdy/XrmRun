using System;
using Microsoft.Xrm.Sdk;

namespace XrmRun.Host
{
    /// <summary>
    /// A service that can send its requests as another user (spec 4.3 RunAs, 5 As and TryAs): Dataverse's CallerId, as
    /// <c>CrmServiceClient.CallerId</c> holds it. Give it only for the run's own service instance (spec 6.4), never for the service
    /// XrmToolBox shares with other tools: XrmRun sets CallerId on whatever implements this. A run that needs to impersonate on a
    /// service that does not implement it fails.
    /// </summary>
    public interface ICallerIdService : IOrganizationService
    {
        /// <summary>The systemuser id every later request runs as; <see cref="Guid.Empty"/> for the connected user.</summary>
        Guid CallerId { get; set; }
    }
}
