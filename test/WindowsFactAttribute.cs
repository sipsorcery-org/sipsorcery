using System;

namespace Xunit
{
    /// <summary>
    /// A fact that only runs on Windows, as System.Drawing.Common needs GDI+. Elsewhere it is skipped.
    /// </summary>
    internal sealed class WindowsFactAttribute : FactAttribute
    {
        public WindowsFactAttribute()
        {
            if (!OperatingSystem.IsWindows())
            {
                Skip = "System.Drawing.Common only works on Windows.";
            }
        }
    }
}
