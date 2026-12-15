namespace Cogito.Supervisor.Providers.Aws.Tests;

/// <summary>Feature 0075 R3: a type's group of EC2's on-demand vCPU quotas, found from its name.</summary>
public sealed class AwsQuotasTests
{
    // Scenario Outline: A type's group
    [Test]
    [Arguments("m7i.large", "L-1216C47A")]
    [Arguments("i4i.large", "L-1216C47A")]
    [Arguments("t3.micro", "L-1216C47A")]
    [Arguments("h1.2xlarge", "L-1216C47A")]
    [Arguments("im4gn.large", "L-1216C47A")]
    [Arguments("inf2.xlarge", "L-1945791B")]
    [Arguments("g6.xlarge", "L-DB2E81BA")]
    [Arguments("gr6.4xlarge", "L-DB2E81BA")]
    [Arguments("vt1.3xlarge", "L-DB2E81BA")]
    [Arguments("p5.48xlarge", "L-417A185B")]
    [Arguments("trn1.2xlarge", "L-2C3B7624")]
    [Arguments("dl1.24xlarge", "L-6E869C2A")]
    [Arguments("hpc7g.4xlarge", "L-F7808C92")]
    [Arguments("x2idn.16xlarge", "L-7295265B")]
    [Arguments("f2.12xlarge", "L-74FC7D96")]
    [Arguments("u7i-12tb.224xlarge", "L-43DA4232")]
    [Arguments("u-6tb1.metal", "L-43DA4232")]
    [Arguments("M7I.LARGE", "L-1216C47A")]
    public async Task ATypesGroupIsFoundFromItsName(string type, string code) =>
        await Assert.That(AwsQuotas.Of(type)?.Code).IsEqualTo(code);

    [Test]
    [Arguments("mac2.metal")]
    [Arguments("mac-m4.metal")]
    [Arguments("q9.large")]
    [Arguments("")]
    public async Task ATypeInNoKnownGroupHasNone(string type) =>
        await Assert.That(AwsQuotas.Of(type)).IsNull();
}
