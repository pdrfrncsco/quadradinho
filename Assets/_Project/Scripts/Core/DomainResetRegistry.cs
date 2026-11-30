using System;
using System.Collections.Generic;
using UnityEngine;

namespace Quadradinho.Core
{
    /// <summary>
    /// Ensures deterministic cleanup of static caches and handlers when Fast Enter Play Mode
    /// runs without Domain Reload in Unity 6.6.
    /// </summary>
    public static class DomainResetRegistry
    {
        private static readonly List<Action> ResetCallbacks = new List<Action>();

        /// <summary>
        /// Registers a callback to reset static state on subsystem registration.
        /// </summary>
        public static void Register(Action resetAction)
        {
            if (resetAction != null && !ResetCallbacks.Contains(resetAction))
            {
                ResetCallbacks.Add(resetAction);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetAll()
        {
            for (int i = 0; i < ResetCallbacks.Count; i++)
            {
                ResetCallbacks[i]?.Invoke();
            }
            ResetCallbacks.Clear();
        }
    }
}
