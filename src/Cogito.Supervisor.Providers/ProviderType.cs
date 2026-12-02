namespace Cogito.Supervisor.Providers;

// What a machine is (ADR-0460): vCPU, memory, disk (total and free), architecture, operating system and GPU, the
// provider's own and never typed by a person.
public sealed record SizeSpecification(
    int Vcpu,
    int MemoryMib,
    int DiskGib,
    int? DiskFreeGib,
    string Architecture,
    string? Os,
    int? GpuCount = null,
    string? GpuModel = null);

// One of a provider's types in an environment, with its specification, and the name it is shown by when no configuration
// names it.
public sealed record ProviderType(string Type, SizeSpecification Specification, string? DisplayName = null);
