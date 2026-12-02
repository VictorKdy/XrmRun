using System;
using System.Collections.Generic;
using System.Linq;

namespace XrmRun.Core
{
    /// <summary>
    /// Classifies a Dataverse request by its message name (spec 7.2). Every message of the SDK XrmToolBox ships has an explicit
    /// entry, and so does Predict, which those DLLs lack; a name the table does not know is Unknown. Next to the category, a
    /// message that acts outside Dataverse has its external-send kind. Names never match by prefix: a Custom API called RetrieveAndDelete is Unknown.
    /// </summary>
    public static class MessageClassifier
    {
        const string ExecuteMultiple = "ExecuteMultiple";
        const string ExecuteTransaction = "ExecuteTransaction";
        const string ExecuteAsync = "ExecuteAsync";

        // Only returns data. Every entry here must be on the reviewed read list of the tests.
        static readonly string[] Read =
        {
            "Retrieve", "RetrieveMultiple", "WhoAmI",
            "RetrieveAadUserPrivileges", "RetrieveAadUserRoles", "RetrieveAadUserSetOfPrivilegesByIds", "RetrieveAadUserSetOfPrivilegesByNames",
            "RetrieveAbsoluteAndSiteCollectionUrl", "RetrieveActivePath", "RetrieveAllChildUsersSystemUser", "RetrieveAllEntities",
            "RetrieveAllManagedProperties", "RetrieveAllOptionSets", "RetrieveAnalyticsStoreDetails", "RetrieveAppComponents",
            "RetrieveApplicationRibbon", "RetrieveAttribute", "RetrieveAttributeChangeHistory", "RetrieveAuditDetails",
            "RetrieveAuditPartitionList", "RetrieveAvailableLanguages", "RetrieveBusinessHierarchyBusinessUnit", "RetrieveByGroupResource",
            "RetrieveByResourceResourceGroup", "RetrieveByResourcesService", "RetrieveByTopIncidentProductKbArticle",
            "RetrieveByTopIncidentSubjectKbArticle", "RetrieveChannelAccessProfilePrivileges", "RetrieveCurrentOrganization",
            "RetrieveDataEncryptionKey", "RetrieveDependenciesForDelete", "RetrieveDependenciesForUninstall", "RetrieveDependentComponents",
            "RetrieveDeploymentLicenseType", "RetrieveDeprovisionedLanguages", "RetrieveDuplicates", "RetrieveEntity", "RetrieveEntityChanges",
            "RetrieveEntityKey", "RetrieveEntityRibbon", "RetrieveExchangeAppointments", "RetrieveExchangeRate", "RetrieveFeatureControlSetting",
            "RetrieveFeatureControlSettings", "RetrieveFeatureControlSettingsByNamespace", "RetrieveFilteredForms", "RetrieveFormXml",
            "RetrieveFormattedImportJobResults", "RetrieveInstalledLanguagePackVersion", "RetrieveInstalledLanguagePacks", "RetrieveLicenseInfo",
            "RetrieveLocLabels", "RetrieveMailboxTrackingFolders", "RetrieveManagedProperty", "RetrieveMembersBulkOperation", "RetrieveMembersTeam",
            "RetrieveMetadataChanges", "RetrieveMissingComponents", "RetrieveMissingDependencies", "RetrieveOptionSet", "RetrieveOrganizationInfo",
            "RetrieveOrganizationResources", "RetrieveParentGroupsResourceGroup", "RetrieveParsedDataImportFile", "RetrievePersonalWall",
            "RetrievePrincipalAccess", "RetrievePrincipalAccessInfo", "RetrievePrincipalAttributePrivileges", "RetrievePrincipalSyncAttributeMappings",
            "RetrievePrivilegeSet", "RetrieveProcessInstances", "RetrieveProductProperties", "RetrieveProvisionedLanguagePackVersion",
            "RetrieveProvisionedLanguages", "RetrieveRecordChangeHistory", "RetrieveRecordWall", "RetrieveRelationship", "RetrieveRequiredComponents",
            "RetrieveRolePrivilegesRole", "RetrieveSharedLinks", "RetrieveSharedPrincipalsAndAccess", "RetrieveSubGroupsResourceGroup",
            "RetrieveSubsidiaryTeamsBusinessUnit", "RetrieveSubsidiaryUsersBusinessUnit", "RetrieveTeamPrivileges", "RetrieveTeamsSystemUser",
            "RetrieveTimelineWallRecords", "RetrieveTimestamp", "RetrieveTotalRecordCount", "RetrieveUnpublished", "RetrieveUnpublishedMultiple",
            "RetrieveUserLicenseInfo", "RetrieveUserPrivilegeByPrivilegeId", "RetrieveUserPrivilegeByPrivilegeName", "RetrieveUserPrivileges",
            "RetrieveUserQueues", "RetrieveUserSetOfPrivilegesByIds", "RetrieveUserSetOfPrivilegesByNames", "RetrieveUserSettingsSystemUser",
            "RetrieveUsersPrivilegesThroughTeams", "RetrieveVersion",
            "ExecuteFetch", "ExecuteByIdSavedQuery", "ExecuteByIdUserQuery", "FetchXmlToQueryExpression", "QueryExpressionToFetchXml",
            "QuerySchedule", "QueryMultipleSchedules", "Search", "ExpandCalendar", "FindParentResourceGroup",
            "SearchByBodyKbArticle", "SearchByKeywordsKbArticle", "SearchByTitleKbArticle", "FullTextSearchKnowledgeArticle", "Rollup",
            "Validate", "ValidateApp", "ValidateFetchXmlExpression", "ValidateRecurrenceRule", "ValidateSavedQuery", "ValidateUnpublished",
            "IsBackOfficeInstalled", "IsComponentCustomizable", "IsDataEncryptionActive", "IsValidStateTransition",
            "CanBeReferenced", "CanBeReferencing", "CanManyToMany", "GetValidManyToMany", "GetValidReferencedEntities", "GetValidReferencingEntities",
            "GetAllTimeZonesWithDisplayName", "GetTimeZoneCodeByLocalizedName", "LocalTimeFromUtcTime", "UtcTimeFromLocalTime",
            "GetAutoNumberSeed", "GetDecryptionKey", "GetDefaultPriceLevel", "GetFileSasUrl", "GetPreferredSolution", "GetQuantityDecimal",
            "GetReportHistoryLimit", "PreferredSolutionUsedBy", "GetDistinctValuesImportFile", "GetHeaderColumnsImportFile", "ExportMappingsImportMap",
            "CheckIncomingEmail", "CheckPromoteEmail", "FormatAddress", "InitializeFrom", "DownloadBlock", "DownloadReportDefinition",
            "InitializeAnnotationBlocksDownload", "InitializeAttachmentBlocksDownload", "InitializeFileBlocksDownload",
            // The user's decision (2026-12-01): they return a value and store nothing.
            "CalculateTotalTimeIncident", "InstantiateTemplate"
        };

        // Creates, changes or deletes rows, or their sharing and ownership.
        static readonly string[] DataWrite =
        {
            "Create", "Update", "Delete", "Upsert", "Associate", "Disassociate", "Assign", "SetState", "Merge",
            "CreateMultiple", "UpdateMultiple", "UpsertMultiple", "DeleteMultiple", "GrantAccess", "ModifyAccess", "RevokeAccess",
            "AssociateEntities", "DisassociateEntities", "CompoundCreate", "CompoundUpdate", "BulkDelete", "BulkDetectDuplicates",
            "AddItemCampaign", "AddItemCampaignActivity", "AddListMembersList", "AddMemberList", "AddMembersTeam", "AddPrincipalToQueue",
            "AddProductToKit", "AddRecurrence", "AddSubstituteProduct", "AddToQueue", "AddUserToRecordTeam",
            "ApplyRecordCreationAndUpdateRule", "ApplyRoutingRule", "AutoMapEntity", "CalculatePrice",
            "CancelContract", "CancelSalesOrder", "CloneContract", "CloneProduct", "CloseIncident", "CloseQuote",
            "CommitAnnotationBlocksUpload", "CommitAttachmentBlocksUpload", "CommitFileBlocksUpload",
            "InitializeAnnotationBlocksUpload", "InitializeAttachmentBlocksUpload", "InitializeFileBlocksUpload", "UploadBlock", "DeleteFile",
            "CompoundUpdateDuplicateDetectionRule", "ConvertDateAndTimeBehavior", "ConvertKitToProduct", "ConvertProductToKit",
            "ConvertOwnerTeamToAccessTeam", "ConvertQuoteToSalesOrder", "ConvertSalesOrderToInvoice",
            "CopyCampaign", "CopyCampaignResponse", "CopyDynamicListToStatic", "CopyMembersList",
            "CreateActivitiesList", "CreateAsyncJobToRevokeInheritedAccess", "CreateException", "CreateInstance",
            "CreateKnowledgeArticleTranslation", "CreateKnowledgeArticleVersion", "DeleteAuditData", "DeleteOpenInstances", "DeleteRecordChangeHistory",
            "DeliverImmediatePromoteEmail", "DeliverIncomingEmail", "DeliverPromoteEmail", "ProcessInboundEmail", "FulfillSalesOrder",
            "GenerateInvoiceFromOpportunity", "GenerateQuoteFromOpportunity", "GenerateSalesOrderFromOpportunity",
            "GetInvoiceProductsFromOpportunity", "GetQuoteProductsFromOpportunity", "GetSalesOrderProductsFromOpportunity",
            "GenerateSharedLink", "GrantAccessUsingSharedLink", "RevokeSharedLink", "GenerateSocialProfile",
            "ImportMappingsImportMap", "ImportRecordsImport", "ParseImport", "TransformImport", "IncrementKnowledgeArticleViewCount",
            "InstallSampleData", "UninstallSampleData", "InstantiateFilters", "ResetUserFilters",
            "LockInvoicePricing", "LockSalesOrderPricing", "UnlockInvoicePricing", "UnlockSalesOrderPricing", "LoseOpportunity", "WinOpportunity", "WinQuote",
            "MakeAvailableToOrganizationReport", "MakeAvailableToOrganizationTemplate", "MakeUnavailableToOrganizationReport", "MakeUnavailableToOrganizationTemplate",
            "PickFromQueue", "ReleaseToQueue", "RemoveFromQueue", "RouteTo", "PublishDuplicateRule", "UnpublishDuplicateRule",
            "PublishProductHierarchy", "PublishTheme", "QualifyLead", "QualifyMemberList", "ReassignObjectsOwner", "ReassignObjectsSystemUser", "Recalculate",
            "RemoveItemCampaign", "RemoveItemCampaignActivity", "RemoveMemberList", "RemoveMembersTeam", "RemoveParent", "RemoveProductFromKit",
            "RemoveRelated", "RemoveSubstituteProduct", "RemoveUserFromRecordTeam", "RenewContract", "RenewEntitlement", "RevertProduct", "ReviseQuote",
            "SetBusinessEquipment", "SetBusinessSystemUser", "SetParentBusinessUnit", "SetParentSystemUser", "SetParentTeam",
            "SetPreferredSolution", "SetProcess", "SetRelated", "SetReportRelated", "SyncBulkOperation", "UpdateProductProperties", "UpdateUserSettingsSystemUser",
            // The user's decisions (2026-12-01): email and fax senders (see ExternalSends), calculations that store their result,
            // a number or token consumed, scheduling.
            "SendEmail", "SendEmailFromTemplate", "SendTemplate", "SendBulkMail", "SendFax", "BackgroundSendEmail",
            "DistributeCampaignActivity", "PropagateByExpression", "CalculateRollupField", "CalculateActualValueOpportunity",
            "GetNextAutoNumberValue", "GetTrackingTokenEmail", "Book", "ImmediateBook", "Reschedule",
            // Runs an AI Builder / Copilot Studio prompt (bound to msdyn_aimodel). Not in the SDK DLLs: listed on purpose.
            "Predict"
        };

        // Changes the schema or a customization (tables, columns, relationships, choices, keys, forms, apps, processes, labels).
        static readonly string[] MetadataWrite =
        {
            "CreateEntity", "UpdateEntity", "DeleteEntity", "CreateAttribute", "UpdateAttribute", "DeleteAttribute",
            "CreateOneToMany", "CreateManyToMany", "CreateCustomerRelationships", "CreatePolymorphicLookupAttribute", "UpdateRelationship", "DeleteRelationship",
            "CreateOptionSet", "UpdateOptionSet", "DeleteOptionSet", "InsertOptionValue", "UpdateOptionValue", "DeleteOptionValue", "OrderOption",
            "InsertStatusValue", "UpdateStateValue", "CreateEntityKey", "DeleteEntityKey", "ReactivateEntityKey", "SetAutoNumberSeed", "SetLocLabels",
            "AddAppComponents", "RemoveAppComponents", "CloneMobileOfflineProfile", "CopySystemForm", "CreateWorkflowFromTemplate",
            "InitializeModernFlowFromAsyncWorkflow", "QueueUpdateRibbonClientMetadata", "UpdateRibbonClientMetadata",
            // The user's decisions (2026-12-01): security role and channel access privileges, languages, card types.
            "AddPrivilegesRole", "RemovePrivilegeRole", "ReplacePrivilegesRole", "AddChannelAccessProfilePrivileges",
            "ProvisionLanguage", "ProvisionLanguageAsync", "DeprovisionLanguage", "ImportCardTypeSchema"
        };

        // Solution import, export, publish and component moves (serialised per environment, spec 6.4).
        static readonly string[] Solution =
        {
            "ImportSolution", "ImportSolutionAsync", "ImportSolutions", "ExportSolution", "ExportSolutionAsync", "DownloadSolutionExportData",
            "PublishXml", "PublishAllXml", "PublishAllXmlAsync", "AddSolutionComponent", "RemoveSolutionComponent", "UpdateSolutionComponent",
            "CloneAsPatch", "CloneAsSolution", "DeleteAndPromote", "DeleteAndPromoteAsync", "StageAndUpgrade", "StageAndUpgradeAsync", "StageSolution",
            "UninstallSolutionAsync", "ImportTranslation", "ImportTranslationAsync", "ExportTranslation", "ImportFieldTranslation", "ExportFieldTranslation"
        };

        // Listed on purpose as Unknown (denied by default), the user's decision (2026-12-01): no classic workflows in their
        // environments, and feature, encryption and service endpoint switches.
        static readonly string[] ReviewedUnknown =
        {
            "ExecuteWorkflow", "SetFeatureStatus", "UpdateFeatureConfig", "SetDataEncryptionKey", "TriggerServiceEndpointCheck"
        };

        // Messages that act outside Dataverse, with what they do there (spec 7.2): the run flags each one, real or simulated.
        static readonly Dictionary<string, ExternalSendKind> ExternalSends = new Dictionary<string, ExternalSendKind>(StringComparer.OrdinalIgnoreCase)
        {
            { "SendEmail", ExternalSendKind.Email }, { "SendEmailFromTemplate", ExternalSendKind.Email }, { "SendTemplate", ExternalSendKind.Email },
            { "SendBulkMail", ExternalSendKind.Email }, { "BackgroundSendEmail", ExternalSendKind.Email },
            { "DistributeCampaignActivity", ExternalSendKind.Email }, { "PropagateByExpression", ExternalSendKind.Email },
            { "SendFax", ExternalSendKind.Fax },
            { "Predict", ExternalSendKind.AiCall }
        };

        static readonly Dictionary<string, Category> Table = Build();

        static Dictionary<string, Category> Build()
        {
            var table = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
            void Add(Category category, IEnumerable<string> messages)
            {
                foreach (var message in messages) table.Add(message, category); // throws on a message listed twice
            }
            Add(Category.Read, Read);
            Add(Category.DataWrite, DataWrite);
            Add(Category.MetadataWrite, MetadataWrite);
            Add(Category.Solution, Solution);
            Add(Category.Unknown, ReviewedUnknown);
            return table;
        }

        // Ranks categories by how far they reach: a mixed batch falls in its farthest-reaching one, Unknown (denied by default) above
        // all; a message override that moves a message down this order loosens it.
        static int Reach(Category category)
        {
            switch (category)
            {
                case Category.Read: return 0;
                case Category.DataWrite: return 1;
                case Category.CustomAPI: return 2;
                case Category.MetadataWrite: return 3;
                case Category.Solution: return 4;
                default: return 5;
            }
        }

        /// <summary>
        /// The category of a message. A batch (ExecuteMultiple, ExecuteTransaction) and ExecuteAsync need their inner requests:
        /// Unknown here.
        /// </summary>
        public static Category Classify(string message) => Classify(message, null);

        /// <summary>
        /// The category of a message; a batch is classified by its inner requests: Read when all are Read, else the farthest-reaching
        /// category among them (Unknown if any is Unknown, or if it has none). ExecuteAsync is classified the same way by its one
        /// inner request. A batch or an ExecuteAsync inside a batch or an ExecuteAsync is Unknown.
        /// </summary>
        public static Category Classify(string message, IEnumerable<string> innerMessages) => Classify(message, innerMessages, null);

        /// <summary>
        /// The category of a message, as <see cref="Classify(string, IEnumerable{string})"/>, with the connection's Custom APIs: a name
        /// the SDK table does not list is CustomAPI when <paramref name="isCustomApi"/> says it is in the connection's customapi table
        /// (spec 7.2). A name the SDK lists keeps its category, so a Custom API named like an SDK message never loosens it.
        /// </summary>
        /// <param name="isCustomApi">Whether a message is one of the connection's Custom APIs; asked only for names the SDK table does not list. Null: none is.</param>
        public static Category Classify(string message, IEnumerable<string> innerMessages, Func<string, bool> isCustomApi) => Classify(message, innerMessages, isCustomApi, null);

        /// <summary>
        /// The category of a message, as <see cref="Classify(string, IEnumerable{string}, Func{string, bool})"/>, with the user's
        /// message overrides (spec 7.2): an override replaces the default category of an SDK message or of a name the table does not
        /// list. One of the connection's Custom APIs the SDK table does not list stays CustomAPI: its overrides live in the APIs tab.
        /// </summary>
        /// <param name="overrides">The user's message overrides; null: none.</param>
        public static Category Classify(string message, IEnumerable<string> innerMessages, Func<string, bool> isCustomApi, MessageOverrides overrides)
        {
            if (string.IsNullOrEmpty(message)) return Category.Unknown;
            if (GoesByInnerRequests(message))
            {
                // Only names reach here: a wrapper inside a wrapper comes without its own inner requests, so it is Unknown.
                var inner = (innerMessages ?? Enumerable.Empty<string>()).Select(m => GoesByInnerRequests(m) ? Category.Unknown : Classify(m, null, isCustomApi, overrides)).ToList();
                return inner.Count == 0 ? Category.Unknown : inner.OrderByDescending(Reach).First();
            }
            var overridden = overrides?.Of(message);
            if (Table.TryGetValue(message, out var category)) return overridden ?? category;
            if (isCustomApi != null && isCustomApi(message)) return Category.CustomAPI;
            return overridden ?? Category.Unknown;
        }

        /// <summary>
        /// True when moving a message from <paramref name="from"/> to <paramref name="to"/> loosens it: the new category reaches less
        /// far (Read, then Data write, Custom API, Metadata write, Solution, Unknown), so Layer A tends to let it through more often.
        /// </summary>
        public static bool Loosens(Category from, Category to) => Reach(to) < Reach(from);

        /// <summary>True for a name a message override may apply to: not empty, and not a wrapper classified by its inner requests.</summary>
        public static bool CanOverride(string message) => !string.IsNullOrWhiteSpace(message) && !GoesByInnerRequests(message.Trim());

        /// <summary>Every message the default classification lists, the wrappers (classified by their inner requests) left out.</summary>
        public static IEnumerable<string> DefaultMessages => Table.Keys;

        /// <summary>
        /// What the message does outside Dataverse (an email, a fax, an AI call), or null when it stays inside. ExecuteAsync has the
        /// marker of its inner request, which the caller asks for by that request's name.
        /// </summary>
        public static ExternalSendKind ExternalSendOf(string message) =>
            !string.IsNullOrEmpty(message) && ExternalSends.TryGetValue(message, out var kind) ? kind : null;

        /// <summary>True for ExecuteMultiple and ExecuteTransaction, whose category comes from their inner requests.</summary>
        public static bool IsBatch(string message) =>
            string.Equals(message, ExecuteMultiple, StringComparison.OrdinalIgnoreCase) || string.Equals(message, ExecuteTransaction, StringComparison.OrdinalIgnoreCase);

        /// <summary>True for ExecuteAsync, whose category comes from the one request it runs in the background.</summary>
        public static bool IsExecuteAsync(string message) => string.Equals(message, ExecuteAsync, StringComparison.OrdinalIgnoreCase);

        /// <summary>True when the message has an explicit entry (every SDK message does), false for a name the table does not know.</summary>
        public static bool IsListed(string message) => !string.IsNullOrEmpty(message) && (GoesByInnerRequests(message) || Table.ContainsKey(message));

        static bool GoesByInnerRequests(string message) => IsBatch(message) || IsExecuteAsync(message);
    }
}
