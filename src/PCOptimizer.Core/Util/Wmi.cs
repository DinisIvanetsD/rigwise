using System.Management;

namespace PCOptimizer.Core.Util;

public static class Wmi
{
    /// <summary>
    /// Consulta com tempo limite do lado do WMI (semi-síncrona: o WMI desiste se o próximo resultado demorar mais do
    /// que <paramref name="timeout"/>, e dá TimeoutException). O <paramref name="ct"/> é visto antes de começar e
    /// entre resultados: uma chamada ao WMI já em curso não se interrompe, só se deixa de pedir mais.
    /// </summary>
    public static void Query(string query, TimeSpan timeout, CancellationToken ct, Action<ManagementBaseObject> each, string? scope = null)
    {
        ct.ThrowIfCancellationRequested();
        var options = new System.Management.EnumerationOptions { Timeout = timeout, ReturnImmediately = true, Rewindable = false };
        using var s = scope is null
            ? new ManagementObjectSearcher(new ManagementScope(@"root\CIMV2"), new ObjectQuery(query), options)
            : new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(query), options);
        try
        {
            foreach (var o in s.Get())
            {
                using (o)
                {
                    ct.ThrowIfCancellationRequested();
                    each(o);
                }
            }
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.Timedout)
        {
            throw new TimeoutException(Loc.T("O WMI não respondeu a tempo."), ex);
        }
    }

    /// <summary>Corre uma consulta WMI (root\CIMV2) e chama <paramref name="each"/> por resultado. Erros são ignorados.</summary>
    public static void Each(string query, Action<ManagementBaseObject> each, TimeSpan? timeout = null)
    {
        try
        {
            if (timeout is TimeSpan t)
            {
                Query(query, t, CancellationToken.None, each);
                return;
            }
            using var s = new ManagementObjectSearcher(query);
            foreach (var o in s.Get())
            {
                using (o) each(o);
            }
        }
        catch { }
    }
}
