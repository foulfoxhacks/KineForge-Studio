// SPDX-License-Identifier: Apache-2.0
using KineForge.Spatial.Contracts;

namespace KineForge.Media;

/// <summary>Thread-safe holder for a module's <see cref="Capability"/> that raises the change event
/// only when the state or reason actually changes.</summary>
internal sealed class ModuleState
{
    private readonly object _gate = new();
    private Capability _capability;

    public ModuleState(Capability initial) => _capability = initial;

    public Capability Current { get { lock (_gate) return _capability; } }

    public event Action<Capability>? Changed;

    public void Set(Capability next)
    {
        lock (_gate)
        {
            if (_capability == next) return;
            _capability = next;
        }
        Changed?.Invoke(next);
    }
}
