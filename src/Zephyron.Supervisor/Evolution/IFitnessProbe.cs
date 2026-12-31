using Zephyron.Zapret;
using Zephyron.Zapret.Evolution;

namespace Zephyron.Supervisor.Evolution;

/// <summary>
/// Абстракция оценщика приспособленности пресетов для эволюции и модульного тестирования.
/// </summary>
public interface IFitnessProbe
{
    string ZapretRoot { get; }
    string WinwsPath { get; }

    Task<ProbeOutcome> ProbeHostAsync(string host, int timeoutSeconds = 4, CancellationToken ct = default);

    Task<FitnessResult> EvaluateAsync(
        PresetIndividual individual,
        ZapretPreset templatePreset,
        EvolutionSettings settings,
        CancellationToken ct);

    Task<CrossServiceSynergyResult> VerifySynergyAsync(
        PresetIndividual individual,
        ZapretPreset templatePreset,
        EvolutionSettings settings,
        CancellationToken ct);
}
