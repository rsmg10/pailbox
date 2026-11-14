using Amazon.S3;
using Pailbox.Core.Browsing;
using Pailbox.Core.Buckets;
using Pailbox.Core.Capabilities;
using Pailbox.Core.Connections;
using Pailbox.Core.Operations;
using Pailbox.Core.Permissions;
using Pailbox.Core.Sharing;
using Pailbox.Core.Transfers;
using Pailbox.Core.Versions;

namespace Pailbox.Desktop.Services;

/// <summary>Everything bound to one connected profile.</summary>
public sealed class ConnectionSession : IDisposable
{
    private readonly CapabilityCache _capabilities;

    public ConnectionSession(ConnectionProfile profile, IAmazonS3 client, CapabilityCache capabilities, AppSettings settings)
    {
        Profile = profile;
        Client = client;
        _capabilities = capabilities;
        Browser = new ObjectBrowser(client);
        Operations = new ObjectOperations(client);
        Properties = new ObjectPropertiesService(client);
        Acls = new AclService(client);
        Buckets = new BucketSettingsService(client);
        Versions = new VersionService(client);
        Presigner = new Presigner(client);
        Links = new LinkBuilder(profile);
        Transfers = new TransferQueue(client, new TransferOptions
        {
            MaxParallel = settings.MaxParallelTransfers,
            Limiter = new BandwidthLimiter { BytesPerSecond = settings.BandwidthLimitKBps * 1024 },
        });
    }

    public ConnectionProfile Profile { get; }
    public IAmazonS3 Client { get; }
    public ObjectBrowser Browser { get; }
    public ObjectOperations Operations { get; }
    public ObjectPropertiesService Properties { get; }
    public AclService Acls { get; }
    public BucketSettingsService Buckets { get; }
    public VersionService Versions { get; }
    public Presigner Presigner { get; }
    public LinkBuilder Links { get; }
    public TransferQueue Transfers { get; }

    public CapabilityReport? CapabilitiesFor(string bucket) => _capabilities.Find(Profile.Name, bucket);

    public void SaveCapabilities(CapabilityReport report) => _capabilities.Save(Profile.Name, report);

    public void MarkUnsupported(string bucket, FeatureNotSupportedException e) =>
        _capabilities.MarkUnsupported(Profile.Name, bucket, e.Capability, e.InnerException?.Message ?? e.Message);

    public void Dispose()
    {
        Transfers.CancelAll();
        Client.Dispose();
    }
}
