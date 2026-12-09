namespace PCOptimizer.Core.Recovery;

/// <summary>Registo opcional do que os leitores de disco veem (pastas, entradas). Só serve para diagnosticar discos reais; desligado por omissão.</summary>
public static class RecoveryTrace
{
    public static Action<string>? Log { get; set; }
}
