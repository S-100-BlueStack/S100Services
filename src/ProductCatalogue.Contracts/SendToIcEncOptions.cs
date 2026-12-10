using ProductCatalogue.Contracts;

namespace ProductCatalogueAPI.Options
{
    /// <summary>Configures independent API approval and Scheduler transport for ENC delivery.</summary>
    public sealed class SendToIcEncOptions
    {
        public const string SectionName = "SendToIcEnc";

        /// <summary>Independent S-102 delivery profile on the API and transport host.</summary>
        public const string BathymetricSectionName = "BathymetricSurfaceDelivery";

        /// <summary>Existing S-102 FTPS intake; configured only on the transport host.</summary>
        public string? IntakeRoot { get; set; }

        public SendToIcEncMode Mode { get; set; } = SendToIcEncMode.Disabled;

        /// <summary>FTPS server used by the delivery worker.</summary>
        public string? Host { get; set; }
        public int Port { get; set; } = 21;
        public string? Username { get; set; }
        /// <summary>Supply through a secret configuration provider or environment variable, never appsettings.json.</summary>
        public string? Password { get; set; }
        /// <summary>Required API operator key for live sends while API authentication is not enabled.</summary>
        public string? OperatorKey { get; set; }
        /// <summary>Existing IC-ENC intake directories. The worker will not replace an existing delivery directory.</summary>
        public string? S57RemoteRoot { get; set; }
        /// <summary>Existing IC-ENC S-101 intake directory.</summary>
        public string? S101RemoteRoot { get; set; }
        /// <summary>Existing disjoint directory from which Scheduler promotes complete deliveries.</summary>
        public string? StagingRoot { get; set; }
    }
}
