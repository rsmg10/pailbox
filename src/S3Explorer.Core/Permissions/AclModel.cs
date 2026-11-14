using Amazon.S3;
using Amazon.S3.Model;

namespace S3Explorer.Core.Permissions;

public enum GranteeKind { User, Group, Email }

public enum AclPermission { Read, Write, ReadAcp, WriteAcp, FullControl }

/// <param name="Grantee">Canonical user id, group URI, or email, depending on <paramref name="Kind"/>.</param>
public sealed record AclGrant(GranteeKind Kind, string Grantee, string? DisplayName, AclPermission Permission)
{
    public const string AllUsersUri = "http://acs.amazonaws.com/groups/global/AllUsers";
    public const string AuthenticatedUsersUri = "http://acs.amazonaws.com/groups/global/AuthenticatedUsers";
    public const string LogDeliveryUri = "http://acs.amazonaws.com/groups/s3/LogDelivery";

    public string GranteeLabel => Grantee switch
    {
        AllUsersUri => "Everyone (public)",
        AuthenticatedUsersUri => "Any authenticated AWS user",
        LogDeliveryUri => "Log delivery",
        _ => DisplayName is { Length: > 0 } name ? $"{name} ({Grantee})" : Grantee,
    };

    public static IReadOnlyList<AclGrant> FromS3(IEnumerable<S3Grant>? grants) => (grants ?? []).Select(g =>
    {
        var (kind, id) = g.Grantee switch
        {
            { URI: { Length: > 0 } uri } => (GranteeKind.Group, uri),
            { EmailAddress: { Length: > 0 } email } => (GranteeKind.Email, email),
            var grantee => (GranteeKind.User, grantee?.CanonicalUser ?? ""),
        };
        return new AclGrant(kind, id, g.Grantee?.DisplayName, ParsePermission(g.Permission?.Value));
    }).ToList();

    public S3Grant ToS3() => new()
    {
        Grantee = Kind switch
        {
            GranteeKind.Group => new S3Grantee { URI = Grantee },
            GranteeKind.Email => new S3Grantee { EmailAddress = Grantee },
            _ => new S3Grantee { CanonicalUser = Grantee, DisplayName = DisplayName },
        },
        Permission = Permission switch
        {
            AclPermission.Read => S3Permission.READ,
            AclPermission.Write => S3Permission.WRITE,
            AclPermission.ReadAcp => S3Permission.READ_ACP,
            AclPermission.WriteAcp => S3Permission.WRITE_ACP,
            _ => S3Permission.FULL_CONTROL,
        },
    };

    private static AclPermission ParsePermission(string? value) => value switch
    {
        "READ" => AclPermission.Read,
        "WRITE" => AclPermission.Write,
        "READ_ACP" => AclPermission.ReadAcp,
        "WRITE_ACP" => AclPermission.WriteAcp,
        _ => AclPermission.FullControl,
    };
}

public sealed record AclInfo(string OwnerId, string? OwnerName, IReadOnlyList<AclGrant> Grants)
{
    public bool IsPublicRead => Grants.Any(g => g.Grantee == AclGrant.AllUsersUri && g.Permission is AclPermission.Read or AclPermission.FullControl);
}
