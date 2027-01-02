using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

sealed class NullDevice : IOutput {
    public bool Lost,Disposed;
    public Blocks Source;
    public void Start(Blocks source) => Source=source;
    public long Clock;
    public long Frames => Lost ? throw new IOException("disconnected") : Clock;
    public string Status => "Null";
    public void Dispose() => Disposed=true;
}

static class Checks {
    static void Require(bool ok,string reason) {
        if(!ok) throw new Exception(reason);
    }
    static Track Tone(int gain=1) {
        byte[] data=new byte[48000*2];
        for(int i=0;i<48000;i++)
            BitConverter.TryWriteBytes(data.AsSpan(i*2),(short)(gain*300*Math.Cos(i*Math.PI/24)));
        return new Track{Name="test.wav",Channels=1,Audio=data};
    }
    static void Verify(Mix mix) {
        var source=new Blocks(mix,0);
        var samples=new float[96000];
        for(int i=0;i<samples.Length;i+=514)
            source.Read(samples.AsSpan(i,Math.Min(514,samples.Length-i)));
        using var stream=new MemoryStream();
        using var w=new BinaryWriter(stream);
        mix.Render(w,0);
        Require(stream.Length==192044,"length");
        for(int i=0;i<samples.Length;i++)
            Require(MathF.Round(samples[i]*32768)==BitConverter.ToInt16(stream.GetBuffer(),44+2*i),"PCM mismatch");
        Require(samples[0]==300f/32768 && samples[1]==300f/32768,"stereo");
        var pair=new float[2];
        source.Seek(24);
        source.Read(pair);
        Require(source.Position(48001)==25,"seek");
        mix[0].Gain=50;
        mix[0].Pan=100;
        source.Publish(mix); source.Seek(0); source.Read(samples.AsSpan(0,960)); source.Read(pair);
        Require(pair[0]==0 && pair[1]==150f/32768,"pan/gain");
        mix[0].Mute=true;
        source.Publish(mix); source.Seek(0); source.Read(samples.AsSpan(0,960)); source.Read(pair);
        Require(pair[1]==0,"mute");
        var phase=new Mix{Tone(),Tone(-1)};
        source=new Blocks(phase,0); source.Read(samples);
        Require(samples.All(x=>x==0),"opposite phase");
        phase[1].Solo=true;
        source.Publish(phase); source.Seek(0); source.Read(samples.AsSpan(0,960)); source.Read(pair);
        Require(pair[0]==-300f/32768,"solo");
        source=new Blocks(new Mix{Tone(100),Tone(100)},0);
        source.Read(samples);
        Require(samples[0]==32767f/32768 && samples[48]==-1,"clipping");
    }
    static void Reference() {
        var mix=new Mix();
        foreach(int n in new[]{773,259,512}) {
            int channels=n==259 ? 1 : 2;
            var data=new byte[2*n*channels];
            for(int i=0;i<n*channels;i++)
                BitConverter.TryWriteBytes(data.AsSpan(2*i),unchecked((short)(i*13463+n*27)));
            mix.Add(new Track{Audio=data,Channels=channels,Gain=n==773?145:83,Pan=n==512?-38:17});
        }
        var blocks=new Blocks(mix,0);
        float[] samples=new float[2*800];
        for(int i=0;i<800;i+=127)
            blocks.Read(samples.AsSpan(i*2,2*Math.Min(127,800-i)));
        using var stream=new MemoryStream();
        using var writer=new BinaryWriter(stream);
        mix.Render(writer,0);
        Require(stream.Length==44+773*4,"tail length");
        int saturations=0;
        for(int i=0;i<800;i++) for(int ch=0;ch<2;ch++) {
            double sum=0;
            foreach(var t in mix) {
                if(i>=t.Frames) continue;
                int index=i*t.Channels+(t.Channels==1?0:ch);
                double balance=Math.Min(1,1+(ch==0?-1:1)*t.Pan/100.0);
                sum+=BitConverter.ToInt16(t.Audio,index*2)*t.Gain/100.0*balance;
            }
            if(Math.Abs(sum)>32768) saturations++;
            double expected=Math.Clamp(sum,-32768,32767);
            int k=i*2+ch;
            Require(Math.Abs(samples[k]*32768-expected)<0.02,"float reference");
            if(i<773) Require(Math.Abs(BitConverter.ToInt16(stream.GetBuffer(),44+k*2)-Math.Round(expected))<=1,"PCM reference");
        }
        Require(saturations>0,"reference clipping");
    }
    static void Ramps() {
        var tone=Tone();
        for(int i=0;i<48000;i++)
            BitConverter.TryWriteBytes(tone.Audio.AsSpan(2*i),(short)(i<24000?16384:-16384));
        var mix=new Mix{tone};
        var b=new Blocks(mix,0);
        var block=new float[960];
        b.Read(block);
        void Change(float left,float right) {
            float l=block[^2],r=block[^1];
            b.Publish(mix);
            b.Read(block.AsSpan(0,202)); b.Read(block.AsSpan(202));
            for(int i=0;i<480;i++) {
                double f=(i+1)/480.0;
                Require(Math.Abs(block[2*i]-(l+(left-l)*f))<0.00001,"L ramp");
                Require(Math.Abs(block[2*i+1]-(r+(right-r)*f))<0.00001,"R ramp");
            }
        }
        tone.Gain=50; Change(.25f,.25f);
        tone.Pan=100; Change(0,.25f);
        tone.Mute=true; Change(0,0);
        tone.Mute=false; Change(0,.25f);
        b.Seek(24000); b.Read(block);
        for(int i=0;i<240;i++)
            Require(Math.Abs(block[2*i+1]-(.25-.5*(i+1)/240))<1e-6,"seek blend");
    }
    static void ConcurrentSeeks() {
        var b=new Blocks(new Mix{Tone()},0);
        float[] block=new float[512];
        void Odd() {
            try { b.Read(block.AsSpan(0,3)); throw new Exception("odd accepted"); }
            catch(ArgumentException) { }
        }
        Odd();
        b.Read(block);
        Require(block[0]==300f/32768,"odd advanced cursor");
        b.Seek(700);
        Odd();
        Require(b.Read(Span<float>.Empty)==0 && b.Position(100)==100 && b.Pending,"old queue");
        b.Read(block);
        Require(b.Position(100)==100 && b.Position(255)==255 && b.Position(256)==700,"156 old frames");

        b=new Blocks(new Mix{Tone()},0);
        b.Read(block);
        int done=0,reads=0;
        var thread=new Thread(()=>{
            while(Volatile.Read(ref done)==0) {
                b.Read(block);
                Interlocked.Increment(ref reads);
            }
        });
        thread.Start();
        try {
            Require(SpinWait.SpinUntil(()=>Volatile.Read(ref reads)>0,2000),"reader timeout");
            for(int i=0;i<100000;i++) {
                b.Seek((i&1)==0?30000:123);
                Require(b.Position(0)==0 && b.Pending,"stationary clock");
                if(i%1000==0) Thread.Yield();
            }
        } finally { Volatile.Write(ref done,1); thread.Join(); }
        long clock=(1L+reads)*256;
        b.Position(clock);
        b.Seek(124);
        b.Read(block);
        Require(b.Position(clock+256)==380 && !b.Pending,"final generation");
    }
    static void Buffered() {
        var mock=new NullDevice();
        using var player=new Player(()=>mock);
        using var ui=new Studio(player);
        ui.ResetMix(new Mix{Tone()},null);
        ui.Show();
        var slider=ui.Seek;
        ui.Jump(47990); ui.Toggle();
        var block=new float[512];
        mock.Source.Read(block);
        ui.Jump(200); ui.Jump(100);
        mock.Clock=20; ui.Poll();
        Require(player.Running && player.Pending && slider.Value==48000,"EOF pending");
        mock.Source.Read(block);
        ui.Jump(45000); mock.Source.Read(block);
        ui.Jump(2000); mock.Source.Read(block);
        foreach(var point in new[]{(255,48000),(256,100),(510,354),(512,45000),(768,2000)}) {
            mock.Clock=point.Item1; ui.Poll();
            Require(player.Running && slider.Value==point.Item2,"queued position");
        }
        slider.Capture=true; slider.Value=600;
        mock.Clock=800; ui.Poll();
        Require(slider.Value==600,"drag");
        slider.Capture=false;
        ui.Poll();
        Require(slider.Value==2032,"release");
        mock.Lost=true; ui.Poll();
        Require(!player.Running && mock.Disposed && slider.Value==2032 && ui.Text.Contains("disconnected"),"fault");
        mock.Lost=false; mock.Clock=0;
        ui.Toggle(); ui.Jump(5); ui.Toggle();
        Require(!player.Running && slider.Value==2032,"stop during seek");
        ui.Close();
        var source=new Blocks(new Mix{Tone()},0);
        for(int i=0;i<200;i++) { source.Seek(i); source.Read(block); }
        Require(source.Position(200*256)==126+74*256 && source.Pending,"backpressure");
        source.Read(block);
        Require(source.Position(200*256)==199 && !source.Pending,"latest seek");
    }
    static void Load() {
        var mix=new Mix();
        for(int i=0;i<8;i++) mix.Add(Tone());
        var source=new Blocks(mix,0);
        float[] block=new float[512];
        for(int i=0;i<100;i++) source.Read(block);
        long start=Stopwatch.GetTimestamp();
        long before=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<11220;i++) {
            if(i%187==0) { source.Position(long.MaxValue/2); source.Seek(0); }
            source.Read(block);
        }
        long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
        Console.WriteLine($"8 tracks x 11220 blocks x 256 frames: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} ms, {bytes} B allocated");
        Require(bytes==0,"render allocation");
    }
    static void Failure(Mix mix) {
        var mock=new NullDevice();
        using var player=new Player(()=>mock);
        player.Start(mix,0);
        mock.Lost=true;
        try { _=player.Position; throw new Exception("disconnect"); }
        catch(IOException) { Require(!player.Running && mock.Disposed,"dispose"); }
        using var missing=new Player(()=>throw new IOException("missing"));
        try { missing.Start(mix,0); throw new Exception("no device"); }
        catch(IOException) { Require(!missing.Running,"missing"); }
    }
    static void UI(Mix mix,bool device) {
        using var ui=new Studio();
        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".dtm2");
        ui.ResetMix(mix,path);
        ui.Show(); Application.DoEvents();
        var row=ui.Row(0);
        var gain=row.Gain;
        var mute=row.MuteToggle;
        gain.Value=60; mute.Checked=true;
        Require(mix[0].Gain==60 && mix[0].Mute,"controls");
        ui.Jump(1000);
        var slider=ui.Seek;
        Require(slider.Value==1000,"slider");
        slider.Focus();
        var msg=new Message();
        var shortcut=typeof(Studio).GetMethod("ProcessCmdKey",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
        mute.Focus();
        Require(!(bool)shortcut.Invoke(ui,new object[]{msg,Keys.Space}),"checkbox Space");
        slider.Focus();
        if(device) {
            Require((bool)shortcut.Invoke(ui,new object[]{msg,Keys.Space}),"Space");
            Thread.Sleep(120);
            Application.DoEvents();
            Require(slider.Value>1000,"UI playback");
            mute.Checked=false;
            ui.Jump(20000);
            for(int i=0;i<30 && slider.Value<=20000;i++) {
                Thread.Sleep(15);
                Application.DoEvents();
            }
            Console.WriteLine($"UI seek {slider.Value}");
            Require(slider.Value>20000,"UI seek");
            ui.Toggle();
        }
        Require((bool)shortcut.Invoke(ui,new object[]{msg,Keys.Control|Keys.S}),"Ctrl+S");
        try { Require(Dtm2.Load(path).Mix[0].Gain==60,"save"); }
        finally { File.Delete(path); }
        Console.WriteLine($"UI DPI {ui.DeviceDpi}, row {row.Size}");
        ui.ResetMix(new Mix(),null);
        ui.Close();
    }
    public static void Run(bool device) {
        try {
            Verify(new Mix{Tone()});
            Reference();
            Ramps();
            IntegrationChecks.Run();
            StorageChecks.Run();
            V3Checks.Run();
            MidiPlaybackChecks.Run();
            ArrangementChecks.Run();
            Buffered();
            ConcurrentSeeks();
            Load();
            Failure(new Mix{Tone()});
            UI(new Mix{Tone()},device);
            if(device) {
                using var p=new Player();
                var m=new Mix{Tone(),Tone()};
                p.Start(m,0);
                Thread.Sleep(200);
                int a=p.Position;
                Console.WriteLine($"WASAPI active={p.Running} frame={a}");
                Require(a>0 && a<48000,"clock");
                m[0].Mute=true; p.Change(m); p.Seek(24000);
                Thread.Sleep(200);
                int b=p.Position;
                Console.WriteLine($"after seek={b}");
                Require(b>24000 && b<48000,"seek clock");
            }
            Console.WriteLine("PASS M1.5");
        } catch(Exception ex) {
            Console.Error.WriteLine(ex);
            Environment.ExitCode=1;
        }
    }
}
