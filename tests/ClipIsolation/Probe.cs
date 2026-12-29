using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

internal class Probe
{
#if COMPARE
    internal sealed class Job
    {
        readonly Func<object> run;
        readonly Func<object, byte[][]> inspect;
        public Job(Func<object> run, Func<object,byte[][]> inspect=null) { this.run=run; this.inspect=inspect; }
        public byte[][] Invoke(out double milliseconds,out long bytes)
        {
            long startAlloc=GC.GetAllocatedBytesForCurrentThread();
            long start=Stopwatch.GetTimestamp();
            object result=run();
            long elapsed=Stopwatch.GetTimestamp()-start;
            bytes=GC.GetAllocatedBytesForCurrentThread()-startAlloc;
            milliseconds=elapsed*1000.0/Stopwatch.Frequency;
            if (inspect!=null) return inspect(result);
            return result as byte[][] ?? new[]{ (byte[])result };
        }
    }
    static void Compare(string name, int n)
    {
        Job[] jobs={ReferenceClip.Checks.Workload(name), TableClipImg.Checks.Workload(name)};
        const int warm=4;
        double[][] time={new double[n],new double[n]};
        long[][] alloc={new long[n],new long[n]};
        long length=0;
        for(int i=-warm;i<n;i++)
        {
            if(i==0) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }
            var output=new byte[2][][];
            for(int j=0;j<2;j++)
            {
                int version=(j+i)&1;
                double ms; long b;
                output[version]=jobs[version].Invoke(out ms,out b);
                if (i>=0) {time[version][i]=ms;alloc[version][i]=b;}
            }
            length=0;
            if(output[0].Length!=output[1].Length) throw new Exception("output count: "+name);
            for(int part=0;part<output[0].Length;part++)
            {
                byte[] a=output[0][part], b=output[1][part];
                if(a.Length!=b.Length) throw new Exception("output length: "+name);
                length+=a.Length;
                for(int k=0;k<a.Length;k++) if(a[k]!=b[k]) throw new Exception("output byte mismatch: "+name);
            }
            if(i>=0) Console.WriteLine("RAW,{0},{1},{2:F6},{3:F6},{4},{5}",name,i,time[0][i],time[1][i],alloc[0][i],alloc[1][i]);
        }
        int med=(n-1)/2,p95=(int)Math.Ceiling(n*0.95)-1;
        for(int i=0;i<2;i++) {Array.Sort(time[i]);Array.Sort(alloc[i]);}
        Console.WriteLine("SUMMARY,{0},{1},{2:F4},{3:F4},{4:F4},{5:F4},{6},{7},{8}",name,n,time[0][med],time[0][p95],
            time[1][med],time[1][p95],alloc[0][med],alloc[1][med],length);
    }
#endif
    [STAThread]
    public static int Main(string[] args)
    {
        Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
        try {
            int failed=TableClipImg.Checks.Run();
            if(failed!=0) return failed;
#if COMPARE
            Console.WriteLine("INFO,4 warmups,alternating AB/BA,ms,median alloc B,output equality per pair");
            Console.WriteLine("HEADER,name,n,old_median,old_p95,new_median,new_p95,old_alloc,new_alloc,bytes_checked");
            foreach(string name in new[]{"text-gate-x10000","project-20x8","tsv-80x12","grid-8x6","grid-50x12","grid-mixed","grid-partial-strike","grid-100x25",
                "merge-100x25","span-overlimit","file-3x","ppt-zip-2MiB","ppt-deflate-256KiB"}) Compare(name,int.Parse(args[0]));
#endif
            return 0;
        }
        catch (Exception e) {Console.WriteLine(e);return 99;}
    }
}
