using System.Collections.Generic;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using XrmRun.Core;

namespace XrmRun.Host
{
    /// <summary>
    /// The Custom API cache of one connection (spec 7.2, 11): its customapi table, read on first need straight from the connection
    /// (a UI read, never a run's request, so Layer A does not gate it, spec 7.3), kept in memory and read again on Refresh. Runs
    /// classify by it; the APIs tab lists it. Safe to share between the UI and a run's thread.
    /// </summary>
    public sealed class CustomApiCache
    {
        readonly IOrganizationService _service;
        // Swapped whole, never changed: the UI thread reads it without waiting for a read in progress.
        volatile CustomApiList _list;

        /// <param name="service">The connection's service, never a run's wrapper.</param>
        public CustomApiCache(IOrganizationService service) => _service = service;

        /// <summary>The list read last; null until the first read. Never reads, never waits.</summary>
        public CustomApiList Loaded => _list;

        /// <summary>
        /// The list, read from the connection if it was never read (two first reads at once may both read; the last one is kept).
        /// Throws what the service throws (no privilege, no connection).
        /// </summary>
        public CustomApiList Get() => _list ?? (_list = Read());

        /// <summary>Reads the customapi table again and keeps the new list. Throws what the service throws; the old list stays then.</summary>
        public CustomApiList Refresh() => _list = Read();

        // A Force stop waits for the read to come back (spec 6.7): it never aborts a call inside the connection's service.
        CustomApiList Read()
        {
            CustomApiList list = null;
            Uninterruptible.Run(() => list = Load(_service));
            return list;
        }

        static CustomApiList Load(IOrganizationService service)
        {
            var query = new QueryExpression("customapi")
            {
                ColumnSet = new ColumnSet("uniquename", "displayname", "isfunction", "boundentitylogicalname", "ismanaged"),
                Orders = { new OrderExpression("uniquename", OrderType.Ascending) },
                PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 }
            };
            var apis = new List<CustomApi>();
            while (true)
            {
                var page = service.RetrieveMultiple(query);
                foreach (var row in page.Entities)
                    apis.Add(new CustomApi(row.GetAttributeValue<string>("uniquename"), row.GetAttributeValue<string>("displayname"), row.GetAttributeValue<bool>("isfunction"),
                        row.GetAttributeValue<string>("boundentitylogicalname"), row.GetAttributeValue<bool>("ismanaged")));
                if (!page.MoreRecords) break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
            return new CustomApiList(apis);
        }
    }
}
