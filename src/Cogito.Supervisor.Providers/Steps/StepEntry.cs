namespace Cogito.Supervisor.Providers;

// What a caller records of a step (feature 0087): what was run and how it ended. The scope it is recorded into numbers,
// redacts, cleans and cuts it into the step that is sent (ADR-0092, ADR-0095).
public sealed record StepEntry(
    string Kind,
    string Name,
    string? Arguments,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    string Outcome,
    int? ExitCode,
    string? Output,
    bool Cut);
