using System;

namespace PCL2Unlock.Guard
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                return GuardHost.Run();
            }
            catch (Exception ex)
            {
                try { GuardLog.Error(ex, "更新守卫异常退出"); } catch { }
                return 1;
            }
        }
    }
}
