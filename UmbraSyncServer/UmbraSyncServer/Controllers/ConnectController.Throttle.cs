#nullable enable

using Microsoft.Extensions.Caching.Memory;

namespace MareSynchronosServer.Controllers;

public sealed partial class ConnectController
{
    /// <summary>
    /// Régénérations de clé : une par UID et par minute, 20 au total par tranche de 10 minutes.
    /// Le cache est borné (SizeLimit) pour ne pas croître avec le nombre d'UID demandés.
    /// </summary>
    private static class RegenerationThrottle
    {
        private static readonly MemoryCache PerUid = new(new MemoryCacheOptions { SizeLimit = 10_000 });
        private static readonly FixedWindow Global = new(20, TimeSpan.FromMinutes(10));
        private static readonly Lock Gate = new();

        public static bool TryAcquire(string uid)
        {
            lock (Gate)
            {
                if (PerUid.TryGetValue(uid, out _)) return false;
                if (!Global.TryAcquire()) return false;
                PerUid.Set(uid, true, new MemoryCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1),
                    Size = 1,
                });
                return true;
            }
        }
    }

    private static class BroadcastThrottle
    {
        private static readonly FixedWindow Window = new(1, TimeSpan.FromMinutes(1));

        public static bool TryAcquire()
        {
            lock (Window) return Window.TryAcquire();
        }
    }

    /// Fenêtre fixe non thread-safe : l'appelant tient le verrou.
    private sealed class FixedWindow(int permits, TimeSpan length)
    {
        private DateTime _start = DateTime.MinValue;
        private int _used;

        public bool TryAcquire()
        {
            var now = DateTime.UtcNow;
            if (now - _start >= length)
            {
                _start = now;
                _used = 0;
            }
            if (_used >= permits) return false;
            _used++;
            return true;
        }
    }
}
