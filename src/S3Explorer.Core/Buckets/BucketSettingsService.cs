using Amazon.S3;
using Amazon.S3.Model;
using S3Explorer.Core.Capabilities;

namespace S3Explorer.Core.Buckets;

public enum VersioningState { Off, Enabled, Suspended }

public sealed record LifecycleRuleModel(
    string Id,
    string Prefix,
    bool Enabled,
    int? ExpirationDays,
    int? NoncurrentVersionExpirationDays,
    int? AbortIncompleteMultipartUploadDays,
    bool HasAdvancedSettings = false)
{
    /// <summary>
    /// True when the rule uses settings this simple model can't show (tag filters, transitions, dates...).
    /// Such rules are read-only in the editor and saved back exactly as they were, matched by <see cref="Id"/>.
    /// </summary>
    public bool HasAdvancedSettings { get; init; } = HasAdvancedSettings;
}

public sealed record CorsRuleModel(
    IReadOnlyList<string> AllowedOrigins,
    IReadOnlyList<string> AllowedMethods,
    IReadOnlyList<string> AllowedHeaders,
    IReadOnlyList<string> ExposeHeaders,
    int? MaxAgeSeconds)
{
    public bool Equals(CorsRuleModel? other) => other is not null
        && AllowedOrigins.SequenceEqual(other.AllowedOrigins) && AllowedMethods.SequenceEqual(other.AllowedMethods)
        && AllowedHeaders.SequenceEqual(other.AllowedHeaders) && ExposeHeaders.SequenceEqual(other.ExposeHeaders)
        && MaxAgeSeconds == other.MaxAgeSeconds;

    public override int GetHashCode() => HashCode.Combine(string.Join(',', AllowedOrigins), string.Join(',', AllowedMethods), MaxAgeSeconds);
}

public sealed class BucketSettingsService(IAmazonS3 client)
{
    public Task CreateBucketAsync(string name, string? region = null, CancellationToken ct = default) =>
        client.PutBucketAsync(new PutBucketRequest
        {
            BucketName = name,
            BucketRegionName = region is { Length: > 0 } and not "us-east-1" ? region : null,
        }, ct);

    /// <summary>Deletes a bucket. With <paramref name="force"/>, first deletes every object, version and pending upload in it.</summary>
    public async Task DeleteBucketAsync(string name, bool force = false, CancellationToken ct = default)
    {
        if (force) await EmptyBucketAsync(name, ct);
        await client.DeleteBucketAsync(new DeleteBucketRequest { BucketName = name }, ct);
    }

    public async Task EmptyBucketAsync(string name, CancellationToken ct = default)
    {
        // Versions first (covers plain objects on versioned buckets), then anything a provider
        // without versioning lists only as plain objects, then unfinished multipart uploads.
        try
        {
            string? keyMarker = null, versionMarker = null;
            do
            {
                var versions = await client.ListVersionsAsync(new ListVersionsRequest { BucketName = name, KeyMarker = keyMarker, VersionIdMarker = versionMarker }, ct);
                var batch = (versions.Versions ?? []).Select(v => new KeyVersion { Key = v.Key, VersionId = v.VersionId }).ToList();
                if (batch.Count > 0) await client.DeleteObjectsAsync(new DeleteObjectsRequest { BucketName = name, Objects = batch, Quiet = true }, ct);
                (keyMarker, versionMarker) = versions.IsTruncated == true ? (versions.NextKeyMarker, versions.NextVersionIdMarker) : (null, null);
            } while (keyMarker != null);
        }
        catch (AmazonS3Exception e) when (S3ErrorClassifier.Classify(e) == CapabilityStatus.Unsupported) { }

        await new Operations.ObjectOperations(client).DeleteAsync(name, [""], ct: ct);

        var uploads = await client.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = name }, ct);
        foreach (var upload in uploads.MultipartUploads ?? [])
            await client.AbortMultipartUploadAsync(name, upload.Key, upload.UploadId, ct);
    }

    public async Task<VersioningState> GetVersioningAsync(string bucket, CancellationToken ct = default)
    {
        var response = await FeatureNotSupportedException.Guard(Capability.Versioning, () =>
            client.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = bucket }, ct));
        var status = response.VersioningConfig?.Status;
        return status == VersionStatus.Enabled ? VersioningState.Enabled
            : status == VersionStatus.Suspended ? VersioningState.Suspended
            : VersioningState.Off;
    }

    /// <summary>Versioning can't be turned fully off once enabled — only suspended.</summary>
    public Task SetVersioningAsync(string bucket, bool enabled, CancellationToken ct = default) =>
        FeatureNotSupportedException.Guard(Capability.Versioning, () =>
            client.PutBucketVersioningAsync(new PutBucketVersioningRequest
            {
                BucketName = bucket,
                VersioningConfig = new S3BucketVersioningConfig { Status = enabled ? VersionStatus.Enabled : VersionStatus.Suspended },
            }, ct));

    public Task<string?> GetPolicyAsync(string bucket, CancellationToken ct = default) =>
        FeatureNotSupportedException.Guard(Capability.BucketPolicy, () => client.GetBucketPolicyOrNullAsync(bucket, ct));

    public Task PutPolicyAsync(string bucket, string policy, CancellationToken ct = default)
    {
        BucketPolicyExtensions.ValidatePolicyJson(policy);
        return FeatureNotSupportedException.Guard(Capability.BucketPolicy, () =>
            client.PutBucketPolicyAsync(new PutBucketPolicyRequest { BucketName = bucket, Policy = policy }, ct));
    }

    public Task DeletePolicyAsync(string bucket, CancellationToken ct = default) =>
        FeatureNotSupportedException.Guard(Capability.BucketPolicy, () =>
            client.DeleteBucketPolicyAsync(new DeleteBucketPolicyRequest { BucketName = bucket }, ct));

    public async Task<IReadOnlyList<CorsRuleModel>> GetCorsAsync(string bucket, CancellationToken ct = default)
    {
        try
        {
            var response = await FeatureNotSupportedException.Guard(Capability.Cors, () =>
                client.GetCORSConfigurationAsync(new GetCORSConfigurationRequest { BucketName = bucket }, ct));
            return (response.Configuration?.Rules ?? []).Select(r => new CorsRuleModel(
                r.AllowedOrigins ?? [], r.AllowedMethods ?? [], r.AllowedHeaders ?? [], r.ExposeHeaders ?? [], r.MaxAgeSeconds)).ToList();
        }
        catch (AmazonS3Exception e) when (e.ErrorCode == "NoSuchCORSConfiguration")
        {
            return [];
        }
    }

    public Task PutCorsAsync(string bucket, IReadOnlyList<CorsRuleModel> rules, CancellationToken ct = default) =>
        FeatureNotSupportedException.Guard(Capability.Cors, () => rules.Count == 0
            ? client.DeleteCORSConfigurationAsync(new DeleteCORSConfigurationRequest { BucketName = bucket }, ct)
            : client.PutCORSConfigurationAsync(new PutCORSConfigurationRequest
            {
                BucketName = bucket,
                Configuration = new CORSConfiguration
                {
                    Rules = rules.Select(r => new CORSRule
                    {
                        AllowedOrigins = r.AllowedOrigins.ToList(),
                        AllowedMethods = r.AllowedMethods.ToList(),
                        AllowedHeaders = r.AllowedHeaders.Count > 0 ? r.AllowedHeaders.ToList() : null,
                        ExposeHeaders = r.ExposeHeaders.Count > 0 ? r.ExposeHeaders.ToList() : null,
                        MaxAgeSeconds = r.MaxAgeSeconds,
                    }).ToList(),
                },
            }, ct));

    public async Task<IReadOnlyList<LifecycleRuleModel>> GetLifecycleAsync(string bucket, CancellationToken ct = default) =>
        (await GetRawLifecycleRulesAsync(bucket, ct)).Select(ToModel).ToList();

    private async Task<List<LifecycleRule>> GetRawLifecycleRulesAsync(string bucket, CancellationToken ct)
    {
        try
        {
            var response = await FeatureNotSupportedException.Guard(Capability.Lifecycle, () =>
                client.GetLifecycleConfigurationAsync(new GetLifecycleConfigurationRequest { BucketName = bucket }, ct));
            return response.Configuration?.Rules ?? [];
        }
        catch (AmazonS3Exception e) when (e.ErrorCode == "NoSuchLifecycleConfiguration")
        {
            return [];
        }
    }

    private static LifecycleRuleModel ToModel(LifecycleRule r)
    {
        var predicate = r.Filter?.LifecycleFilterPredicate;
        var advanced = predicate is not (null or LifecyclePrefixPredicate)
            || r.Transitions is { Count: > 0 } || r.NoncurrentVersionTransitions is { Count: > 0 }
            || r.Expiration?.Date != null || r.Expiration?.ExpiredObjectDeleteMarker == true
            || r.NoncurrentVersionExpiration?.NewerNoncurrentVersions is > 0;
        return new LifecycleRuleModel(
            r.Id ?? "",
#pragma warning disable CS0618 // older providers still return the rule-level Prefix instead of a Filter
            (predicate as LifecyclePrefixPredicate)?.Prefix ?? r.Prefix ?? "",
#pragma warning restore CS0618
            r.Status == LifecycleRuleStatus.Enabled,
            r.Expiration?.Days is > 0 ? r.Expiration.Days : null,
            r.NoncurrentVersionExpiration?.NoncurrentDays is > 0 ? r.NoncurrentVersionExpiration.NoncurrentDays : null,
            r.AbortIncompleteMultipartUpload?.DaysAfterInitiation is > 0 ? r.AbortIncompleteMultipartUpload.DaysAfterInitiation : null,
            advanced);
    }

    public async Task PutLifecycleAsync(string bucket, IReadOnlyList<LifecycleRuleModel> rules, CancellationToken ct = default)
    {
        var existing = rules.Any(r => r.HasAdvancedSettings)
            ? (await GetRawLifecycleRulesAsync(bucket, ct)).ToDictionary(r => r.Id ?? "")
            : [];
        var raw = rules.Select(r => r.HasAdvancedSettings && existing.TryGetValue(r.Id, out var original) ? original : FromModel(r)).ToList();

        await FeatureNotSupportedException.Guard(Capability.Lifecycle, () => raw.Count == 0
            ? client.DeleteLifecycleConfigurationAsync(new DeleteLifecycleConfigurationRequest { BucketName = bucket }, ct)
            : client.PutLifecycleConfigurationAsync(new PutLifecycleConfigurationRequest
            {
                BucketName = bucket, Configuration = new LifecycleConfiguration { Rules = raw },
            }, ct));
    }

    private static LifecycleRule FromModel(LifecycleRuleModel r) => new()
    {
        Id = r.Id,
        Status = r.Enabled ? LifecycleRuleStatus.Enabled : LifecycleRuleStatus.Disabled,
        Filter = new LifecycleFilter { LifecycleFilterPredicate = new LifecyclePrefixPredicate { Prefix = r.Prefix } },
        Expiration = r.ExpirationDays is { } days ? new LifecycleRuleExpiration { Days = days } : null,
        NoncurrentVersionExpiration = r.NoncurrentVersionExpirationDays is { } nc ? new LifecycleRuleNoncurrentVersionExpiration { NoncurrentDays = nc } : null,
        AbortIncompleteMultipartUpload = r.AbortIncompleteMultipartUploadDays is { } ab ? new LifecycleRuleAbortIncompleteMultipartUpload { DaysAfterInitiation = ab } : null,
    };
}
