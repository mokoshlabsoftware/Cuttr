using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Cuttr.App;

internal static class EffectColorPicker
{
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct Options
    {
        public int Size;
        public IntPtr Owner, Instance;
        public uint Color;
        public IntPtr CustomColors;
        public uint Flags;
        public IntPtr CustomData, Hook, Template;
    }
    [DllImport("comdlg32.dll",CharSet=CharSet.Unicode)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChooseColorW(ref Options options);
    internal static string? Pick(Window owner,string argb)
    {
        var current=(Color)ColorConverter.ConvertFromString(argb);
        var palette=Marshal.AllocHGlobal(16*sizeof(int));
        try
        {
            Marshal.Copy(new int[16],0,palette,16);
            var options=new Options{Size=Marshal.SizeOf<Options>(),Owner=new WindowInteropHelper(owner).Handle,
                Color=(uint)(current.R | current.G<<8 | current.B<<16),CustomColors=palette,Flags=3};
            if(!ChooseColorW(ref options))return null;
            return Color.FromArgb(current.A,(byte)options.Color,(byte)(options.Color>>8),(byte)(options.Color>>16)).ToString();
        }
        finally{Marshal.FreeHGlobal(palette);}
    }
}
