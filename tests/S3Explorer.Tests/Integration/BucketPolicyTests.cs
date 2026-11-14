using Amazon.S3.Model;
using S3Explorer.Core.Buckets;
using Shouldly;

namespace S3Explorer.Tests.Integration;

[Collection(MinioCollection.Name)]
public class BucketPolicyTests(MinioFixture minio)
{
    [Fact]
    public async Task No_policy_reads_as_null_not_as_the_error_body()
    {
        var bucket = await minio.CreateBucketAsync();

        (await minio.Client.GetBucketPolicyOrNullAsync(bucket)).ShouldBeNull();
    }

    [Fact]
    public async Task A_set_policy_is_returned_as_json()
    {
        var bucket = await minio.CreateBucketAsync();
        var policy = $$"""
            {"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":["*"]},
            "Action":["s3:GetObject"],"Resource":["arn:aws:s3:::{{bucket}}/public/*"]}]}
            """;
        await minio.Client.PutBucketPolicyAsync(new PutBucketPolicyRequest { BucketName = bucket, Policy = policy });

        var read = await minio.Client.GetBucketPolicyOrNullAsync(bucket);

        read.ShouldNotBeNull();
        read.ShouldContain("s3:GetObject");
        read.ShouldContain($"arn:aws:s3:::{bucket}/public/*");
    }
}
