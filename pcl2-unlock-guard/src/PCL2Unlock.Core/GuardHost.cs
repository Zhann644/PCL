using System;
using System.Threading;

namespace PCL2Unlock
{
    public static class GuardHost
    {
        public static int Run(CancellationToken cancellationToken = default)
        {
            using (Mutex mutex = new Mutex(true, GuardPaths.MutexName, out bool createdNew))
            {
                if (!createdNew) return 0;

                using (EventWaitHandle stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, GuardPaths.StopEventName))
                {
                    stopEvent.Reset();
                    new GuardRunner().Run(stopEvent, cancellationToken);
                }
            }
            return 0;
        }

#if NET8_0_OR_GREATER
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
#endif
        public static bool SignalStop()
        {
            try
            {
                using (EventWaitHandle stopEvent = EventWaitHandle.OpenExisting(GuardPaths.StopEventName))
                {
                    stopEvent.Set();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
