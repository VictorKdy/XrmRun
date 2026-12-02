using System.Collections.Generic;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;

namespace XrmRun.Host
{
    /// <summary>Reads the message names of a connection's sdkmessage table, page by page.</summary>
    static class SdkMessageTable
    {
        public static IReadOnlyList<string> Read(IOrganizationService service)
        {
            var query = new QueryExpression("sdkmessage")
            {
                ColumnSet = new ColumnSet("name"),
                Orders = { new OrderExpression("name", OrderType.Ascending) },
                PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 }
            };
            var names = new List<string>();
            while (true)
            {
                var page = service.RetrieveMultiple(query);
                foreach (var row in page.Entities)
                {
                    var name = row.GetAttributeValue<string>("name");
                    if (!string.IsNullOrWhiteSpace(name)) names.Add(name.Trim());
                }
                if (!page.MoreRecords) break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
            return names;
        }
    }
}
