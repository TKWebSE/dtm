using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Dtm.Editing;
using Dtm.MidiDomain;

static class IntegrationChecks {
    static void Check(bool ok,string message) {
        if(!ok) throw new Exception(message);
    }
    static Mix Signal() {
        var data=new byte[960];
        for(int i=0;i<480;i++) BitConverter.TryWriteBytes(data.AsSpan(i*2),(short)(1000+i));
        return new Mix{new Track{Name="fixture.wav",Channels=1,Audio=data}};
    }
    static void Invalid(Action action) {
        try { action(); } catch(InvalidDataException) { return; }
        throw new Exception("accepted invalid reference");
    }
    public static void Run() {
        var boundary=Signal();
        var edge=new ProjectModel(boundary);
        edge.Audio.Move("C1","T1",Mix.Limit/2-480);
        boundary.Plan=edge.Compile();
        Check(boundary.Frames==Mix.Limit/2,"inclusive limit");
        new Blocks(boundary,boundary.Frames-1).Read(new float[2]);
        edge.Audio.Move("C1","T1",Mix.Limit/2-479);
        boundary.Plan=edge.Compile();
        Invalid(()=>new Blocks(boundary,0));
        Invalid(()=>{ _=boundary.Frames; });
        var source=Signal();
        var project=new ProjectModel(source,new TempoMap(480,48000,
            new[]{new TempoPoint(0,500000),new TempoPoint(480,1000000)}));
        project.ReplaceMidi(project.Tempo,new[]{new Note(60,80,240,480)});
        var timeline=project.Audio;
        timeline.Trim("C1",20,30);
        timeline.Move("C1","T1",5);
        timeline.SetGain("C1",.5);
        timeline.SetFades("C1",2,2);
        timeline.Add(new Clip("B","T1","S1",480,12,100,7));
        var plan=project.Compile();
        Check(plan.Events[0].Start==12000 && plan.Events[0].End==48000,"tempo boundary");
        Check(plan.Frames==48480,"release length");
        project.ReplaceMidi(project.Tempo,Array.Empty<Note>());
        plan=project.Compile();
        source.Plan=plan;
        timeline.Move("B","T1",3000000000L);
        Check(project.Compile().Frames==3000000007L && plan.Frames==19,"64-bit and frozen timeline");
        Array.Clear(source[0].Audio);
        var samples=new float[42];
        new Blocks(source,0).Read(samples);
        using var stream=new MemoryStream();
        using var w=new BinaryWriter(stream);
        source.Render(w,0);
        Check(stream.Length==44+19*4,"output duration");
        for(int i=0;i<21;i++) {
            double expected=0;
            if(i>=5 && i<15) expected=(1015+i)*.5*Math.Min(1,Math.Min(i-5,14-i)/2.0);
            if(i>=12 && i<19) expected+=1100+i-12;
            for(int ch=0;ch<2;ch++) {
                int k=i*2+ch;
                Check(Math.Abs(samples[k]*32768-expected)<.001,"clip reference");
                if(i<19) Check(BitConverter.ToInt16(stream.GetBuffer(),44+2*k)==Math.Round(expected),"clip PCM");
            }
        }
        timeline.Add(new Clip("bad","T1","missing",10,0,0,10));
        Invalid(()=>project.Compile());
        timeline.Undo();
        timeline.Move("B","bad",0);
        Invalid(()=>project.Compile());
        var tiny=new ProjectModel(Signal(),new TempoMap(32767,48000,new[]{new TempoPoint(0,1)}));
        tiny.ReplaceMidi(tiny.Tempo,new[]{new Note(60,80,0,1)});
        Check(tiny.Compile().Events[0].End==1,"one-frame minimum");
        using(var player=new Player(()=>new NullDevice())) {
            using var editor=new Studio(player);
            editor.ResetMix(Signal(),null);
            editor.Jump(50); editor.Toggle(); editor.Jump(300);
            foreach(string command in new[]{"split","move","trim"}) editor.Edit(command);
            Check(player.Pending && editor.mix.Plan==null && player.Running,"pending seek edited old frame");
            editor.Toggle();
        }
        UI();
        Console.WriteLine("PASS integrated clip PCM, MIDI schedule, validation, UI and DTM1 guard");
    }

    static void UI() {
        string dir=Directory.CreateTempSubdirectory().FullName;
        string file=Path.Combine(dir,"test.dtm"), wav=Path.Combine(dir,"mix.wav");
        try {
            Project.Save(file,Signal(),false,false);
            var original=File.ReadAllBytes(file);
            using var ui=new Studio();
            ui.OpenFile(file);
            string saved=Path.Combine(dir,"edit.dtm2");
            ui.PickProjectPath=()=>saved;
            ui.Show();
            if(!ui.SideOpen) ui.ToggleSide();
            Application.DoEvents();
            var panel=ui.Command("位置で分割").Parent;
            void Click(string label) {
                var b=panel.Controls.OfType<Button>().Single(x=>x.Text==label);
                Check(b.Visible && b.Bottom<=panel.ClientSize.Height && b.Right<=panel.ClientSize.Width,"button layout");
                b.PerformClick();
            }
            panel.Controls.OfType<ComboBox>().Single().Focus();
            Check(!ui.ClipKeys,"combo focus");
            ui.Row(0).Gain.Focus();
            Check(!ui.ClipKeys,"fader focus");
            var bar=ui.Command("保存").Parent;
            bool Enabled(string label)=>bar.Controls.Cast<Control>().Single(b=>b.Text==label).Enabled;
            ui.Jump(200); Click("位置で分割");
            Check(Enabled("保存") && !Enabled("＋ WAV") && Enabled("別名保存"),"arranged actions");
            Check(ui.mix.Plan.Regions.Length==2,"split");
            ui.Jump(250); Click("左をトリム");
            ui.Jump(300); Click("位置に移動");
            Check(ui.mix.Frames==530,"move");
            Click("元に戻す"); Check(ui.mix.Frames==480,"undo");
            Click("やり直す"); Check(ui.mix.Frames==530,"redo");
            bool blocked=false;
            try { Project.Save(file,ui.mix,false,true); }
            catch(InvalidOperationException) { blocked=true; }
            Check(blocked && original.SequenceEqual(File.ReadAllBytes(file)),"DTM1 changed");
            Project.Save(wav,ui.mix,true,false);
            var data=File.ReadAllBytes(wav);
            Check(BitConverter.ToInt16(data,44+4*299)==0 &&
                BitConverter.ToInt16(data,44+4*300)==1250,"edited export");
            bar.Controls.OfType<Button>().Single(b=>b.Text=="保存").PerformClick();
            Check(File.Exists(saved) && original.SequenceEqual(File.ReadAllBytes(file)),"migration save");
            for(int i=0;i<4;i++) Click("元に戻す");
            Check(Enabled("保存") && Enabled("＋ WAV"),"reset actions");
            Check(ui.mix.Plan==null && ui.mix.Frames==480,"undo baseline");
            ui.OpenFile(saved);
            Check(ui.mix.Frames==530 && ui.mix.Plan.Regions.Length==2,"UI reopen");
            using var stream=new MemoryStream();
            using var writer=new BinaryWriter(stream);
            ui.mix.Render(writer,0);
            Check(stream.ToArray().SequenceEqual(data),"reopened PCM");
            File.Delete(saved);
            ui.ResetMix(new Mix(),null); ui.Close();
        } finally { File.Delete(file); File.Delete(wav); Directory.Delete(dir); }
    }
}
