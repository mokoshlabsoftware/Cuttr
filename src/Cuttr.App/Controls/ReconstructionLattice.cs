using System.Windows;

namespace Cuttr.App.Controls;

// Display grids share nodes with this fixed displacement field. Choosing another
// grid samples the same surface and never rewrites the stored deformation.
internal sealed class ReconstructionLattice(LayerEffect effect)
{
    internal const int Intervals = 24;
    internal static readonly int[] Counts = [2,3,4,5,7,9,13];
    internal int Columns { get; } = effect.Get("latticeColumns",3);
    internal int Rows { get; } = effect.Get("latticeRows",3);
    private readonly double[] baseline = effect.Get("offsets",new double[18]);
    private readonly double[] field = ReadField(effect);

    private static double[] ReadField(LayerEffect effect)
    {
        var stored=effect.Get("latticeField",Array.Empty<double>());
        return stored.Length==0 ? new double[2*(Intervals+1)*(Intervals+1)] : stored;
    }
    private static double Bernstein(int n,double t) => n switch {0=>(1-t)*(1-t),1=>2*t*(1-t),_=>t*t};

    internal Point Node(int x,int y)
    {
        double u=(double)x/Intervals,v=(double)y/Intervals;
        int k=2*(y*(Intervals+1)+x);
        var point=new Point(u+field[k],v+field[k+1]);
        for(int j=0;j<3;j++)
            for(int i=0;i<3;i++)
            {
                double weight=Bernstein(i,u)*Bernstein(j,v);
                point.X+=weight*baseline[2*(j*3+i)];
                point.Y+=weight*baseline[2*(j*3+i)+1];
            }
        return point;
    }
    internal int StepX=>Intervals/(Columns-1);
    internal int StepY=>Intervals/(Rows-1);
    internal Point Handle(int i)=>Node(i%Columns*StepX,i/Columns*StepY);
    private static double Influence(double distance)
    {
        double t=Math.Max(0,1-Math.Abs(distance));
        return t*t*(3-2*t);
    }
    internal void Move(int i,Vector delta)
    {
        int cx=i%Columns*StepX,cy=i/Columns*StepY;
        for(int y=Math.Max(0,cy-StepY+1);y<=Math.Min(Intervals,cy+StepY-1);y++)
            for(int x=Math.Max(0,cx-StepX+1);x<=Math.Min(Intervals,cx+StepX-1);x++)
            {
                double weight=Influence((double)(x-cx)/StepX)*Influence((double)(y-cy)/StepY);
                int k=2*(y*(Intervals+1)+x);
                field[k]=Math.Clamp(field[k]+delta.X*weight,-1,1);
                field[k+1]=Math.Clamp(field[k+1]+delta.Y*weight,-1,1);
            }
        effect.Set("latticeField",field);
    }
    internal static void Reset(LayerEffect effect)
    {
        effect.Set("offsets",new double[18]);
        effect.Settings.Remove("latticeField");
    }
}
