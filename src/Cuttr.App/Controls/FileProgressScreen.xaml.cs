using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Cuttr.App.Controls;

public partial class FileProgressScreen : UserControl
{
    public FileProgressScreen()
    {
        InitializeComponent();
        L.Set(Cancel,"Content",L.Get("DooRIY"));
    }

    internal void Begin(string operation,string path)
    {
        L.Set(Operation,"Text",operation);
        FileName.Text=Path.GetFileName(path);
        FileName.ToolTip=path;
        Cancel.IsEnabled=true;
        Report(L.Get("AxFiP0"),0,0);
        Visibility=Visibility.Visible;
        Cancel.Focus();
    }

    internal void Report(string stage,int current,int total)
    {
        L.Set(Stage,"Text",stage);
        Meter.IsIndeterminate=total<=0;
        int completed=total>0 ? Math.Clamp(current,0,total) : 0;
        Count.Text=total>0 ? $"{(int)(100L*completed/total)}%  ·  {completed:N0}/{total:N0}" : "";
        Meter.Value=total>0 ? (double)completed/total : 0;
    }

    internal void FinishStage(string stage)
    {
        Cancel.IsEnabled=false;
        Report(stage,0,0);
    }
}
