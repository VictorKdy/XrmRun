using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;

namespace XrmRun.Host
{
    /// <summary>
    /// How Dataverse runs a batch (ExecuteMultiple, ExecuteTransaction), shared by the service wrapper's DryRun and the fake service
    /// so both follow the same rules: what it refuses up front, when it stops, what the response holds.
    /// </summary>
    static class BatchRules
    {
        public static FaultException<OrganizationServiceFault> Refusal(string message) =>
            new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { Message = message }, new FaultReason(message));

        /// <summary>Throws what Dataverse throws before running anything: no Settings, no requests, a batch inside the batch.</summary>
        public static void Check(OrganizationRequest batch, IList<OrganizationRequest> inner)
        {
            if (batch is ExecuteMultipleRequest multiple && multiple.Settings == null) throw Refusal("Required member 'Settings' is missing.");
            if (inner == null || inner.Count == 0) throw Refusal("Required member 'Requests' is missing.");
            if (inner.Any(r => r is ExecuteMultipleRequest || r is ExecuteTransactionRequest)) throw Refusal("ExecuteMultiple and ExecuteTransaction can't hold another batch.");
        }

        /// <summary>Runs a checked batch with <paramref name="execute"/> for each request and builds its response.</summary>
        public static OrganizationResponse Run(OrganizationRequest batch, IList<OrganizationRequest> inner, Func<OrganizationRequest, OrganizationResponse> execute)
        {
            if (batch is ExecuteTransactionRequest transaction)
            {
                // All or nothing: a fault is thrown (the caller rolls back).
                var responses = new OrganizationResponseCollection();
                foreach (var request in inner) responses.Add(execute(request));
                var done = new ExecuteTransactionResponse();
                if (transaction.ReturnResponses == true) done.Results["Responses"] = responses;
                return done;
            }

            // ExecuteMultiple: a fault goes in the responses and stops the batch unless ContinueOnError.
            var settings = ((ExecuteMultipleRequest)batch).Settings;
            var items = new ExecuteMultipleResponseItemCollection();
            var faulted = false;
            for (var index = 0; index < inner.Count; index++)
            {
                try
                {
                    var response = execute(inner[index]);
                    if (settings.ReturnResponses) items.Add(new ExecuteMultipleResponseItem { RequestIndex = index, Response = response });
                }
                catch (FaultException<OrganizationServiceFault> fault)
                {
                    faulted = true;
                    items.Add(new ExecuteMultipleResponseItem { RequestIndex = index, Fault = fault.Detail });
                    if (!settings.ContinueOnError) break;
                }
            }
            var result = new ExecuteMultipleResponse();
            result.Results["Responses"] = items;
            result.Results["IsFaulted"] = faulted;
            return result;
        }
    }
}
