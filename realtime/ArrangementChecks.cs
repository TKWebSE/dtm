using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Drawing;
using Dtm.MidiDomain;

static class ArrangementChecks {
    static void Check(bool ok,string what) {
        if(!ok) throw new Exception("Arrangement: "+what);
    }
    static byte[] Wave(Mix mix) {
        using var s=new MemoryStream();
        using var writer=new BinaryWriter(s);
        mix.Render(writer,0);
        return s.ToArray();
    }
    static void Levels() {
        var pcm=new byte[4000];
        for(int i=0;i<2000;i++) BitConverter.TryWriteBytes(pcm.AsSpan(i*2),(short)1000);
        var mix=new Mix{new Track{Name="constant.wav",Channels=1,Audio=pcm}};
        var model=new ProjectModel(mix);
        var data=MidiTables.Empty.AddTrack("A").AddTrack("B").AddClip(1,0,480).AddClip(2,0,480)
            .AddNote(1,0,480,69,127).AddNote(2,0,480,69,127);
        void Verify(MidiTrackRow a,MidiTrackRow b,bool audioSolo,double factor,int constant) {
            mix[0].Solo=audioSolo;
            model.ApplyMidi(data with {Tracks=[a,b]});
            mix.Plan=model.Compile();
            var wav=Wave(mix);
            var source=new Blocks(mix,0);
            float[] block=new float[4000];
            source.Read(block);
            for(int i=240;i<2000;i++) {
                double expected=constant+factor*4096*Math.Sin(2*Math.PI*440*i/48000);
                for(int ch=0;ch<2;ch++) {
                    Check(Math.Abs(expected-BitConverter.ToInt16(wav,44+4*i+2*ch))<=1,"WAV mix");
                    Check(Math.Abs(expected-block[i*2+ch]*32768)<.01,"playback mix");
                }
            }
        }
        var first=data.Tracks[0] with {Gain=50};
        var second=data.Tracks[1] with {Gain=150};
        Verify(first,second,false,2,1000);
        Verify(first,second with {Mute=true},false,.5,1000);
        Verify(first with {Solo=true},second,false,.5,0);
        Verify(first,second,true,0,1000);
        Verify(first,second with {Solo=true},true,1.5,1000);
        Verify(first,second with {Solo=true,Mute=true},false,0,0);
        Console.WriteLine("PASS per-voice MIDI gain, mute, audio/MIDI solo and shared WAV/playback oracle");
    }
    public static void Run() {
        Levels();
        var device=new NullDevice();
        using var player=new Player(()=>device);
        using var ui=new Studio(player);
        ui.Show();
        Application.DoEvents();
        void Press(string text) {
            var b=ui.Command(text);
            Check(b!=null && b.Visible && b.Enabled && b.Right<=b.Parent.ClientSize.Width,text);
            b.PerformClick();
        }
        Studio.MidiRow Row()=>ui.Everything(ui).OfType<Studio.MidiRow>().First();
        Check(!ui.SideOpen,"initial properties");
        foreach(var size in new[]{new Size(1280,720),new Size(1920,1080)}) {
            ui.ClientSize=size;
            Application.DoEvents();
            Press("＋ MIDIトラック");
            var m=ui.ProjectState.Midi;
            Check(m.Clips[^1].Length==15360 && m.Clips[^1].Id==ui.MidiSelection,"four bars selected");
            Check(Row().Width>500 && Row().Height>=80,"visible lane");
        }
        // Dispatch the actual lane mouse handlers, including capture/cancel.
        void Drag(bool cancel,bool edge) {
            var lane=Row();
            int start=edge ? lane.Width-Theme.Gap-3 : Lanes.Header+20;
            int end=edge ? start-80 : start+80;
            void Send(string name,int x) {
                var method=typeof(Studio.MidiRow).GetMethod(name,
                    System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
                method.Invoke(lane,new object[]{new MouseEventArgs(MouseButtons.Left,1,x,48,0)});
            }
            Send("OnMouseDown",start);
            Send("OnMouseMove",(start+end)/2);
            Send("OnMouseMove",end);
            if(cancel) lane.CancelDrag();
            Send("OnMouseUp",end);
        }
        int priorDepth=ui.UndoDepth;
        Drag(true,false);
        Check(ui.UndoDepth==priorDepth,"cancel drag");
        Drag(false,true);
        Check(ui.UndoDepth==priorDepth+1 && ui.ProjectState.Midi.Clips[0].Length<15360,"single resize");
        Press("Undo");
        Drag(false,false);
        Check(ui.UndoDepth==priorDepth+1 && ui.ProjectState.Midi.Clips[0].Start>0,"single move");
        Press("Undo");
        var clip=ui.MidiSelection;
        ui.PlaceMidi(clip,240,960);
        Press("＋ 4小節");
        int added=ui.MidiSelection;
        Press("クリップ削除");
        Check(ui.MidiSelection==0,"selection cleared");
        Press("Undo");
        Check(ui.ProjectState.Midi.Clips[^1].Id==added,"undo clip ID");
        Press("Redo");
        Press("＋ 4小節");
        Check(ui.MidiSelection>added,"no reuse");
        Row().Title.Focus();
        Row().Title.Text="bad/name";
        ui.Seek.Focus();
        Check(Row().Title.Text=="MIDI 1","invalid name restored");
        Row().Title.Focus();
        Row().Title.Text="Lead";
        ui.Seek.Focus();
        Check(ui.ProjectState.Midi.Tracks[0].Name=="Lead","valid name");
        ui.ResetMix(new Mix{new Track{Name="audio",Audio=new byte[16000],Channels=1}},null);
        ui.Jump(300); ui.Edit("split");
        Press("＋ MIDIトラック");
        Row().Volume.Value=75;
        Row().Muted.Checked=true;
        Check(ui.UndoDepth==4,"combined edits");
        Press("Undo"); Press("Undo");
        Check(Row().Volume.Value==100 && !Row().Muted.Checked,"restore mixer");
        Press("Undo"); Press("Undo");
        Check(ui.mix.Plan==null && ui.ProjectState.Midi.Tracks.Length==0,"restore both domains");
        Press("Redo"); Press("Redo");
        var state=ui.ProjectState.Midi;
        var c=state.Clips.Single();
        try { ui.PlaceMidi(c.Id,-1,c.Length); throw new Exception("invalid edit"); }
        catch(InvalidDataException) { }
        Press("Redo");
        Check(Row().Volume.Value==75,"redo survives rejection");
        Row().Solo.Checked=true;
        Check(!ui.Command("Redo").Enabled,"redo branch");
        ui.Toggle();
        Check(player.Running && !ui.Command("Undo").Enabled && !Row().Volume.Enabled &&
            !ui.Command("＋ MIDIトラック").Enabled,"locked controls");
        int depth=ui.UndoDepth;
        ui.AddMidiTrack(); ui.Edit("undo"); ui.PlaceMidi(c.Id,0,1);
        Check(player.Running && depth==ui.UndoDepth,"no implicit stop or edit");
        ui.Toggle();
        ui.ResetMix(new Mix(),null);
        ui.SetMidi(ui.ProjectState.Tempo,new[]{new Note(69,100,0,480,9)});
        var midi=ui.ProjectState.Midi;
        try { ui.PlaceMidi(midi.Clips[0].Id,0,100); throw new Exception("truncated note"); }
        catch(InvalidDataException) { }
        Check(ReferenceEquals(midi,ui.ProjectState.Midi),"preserve notes");
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".dtm2");
        try {
            Row().Volume.Value=55;
            var wav=Wave(ui.mix);
            string output=path+".wav";
            try {
                ui.PickExportPath=_=>output;
                Check(ui.Save(true,true) && File.ReadAllBytes(output).SequenceEqual(wav),"export command");
            } finally { File.Delete(output); }
            ui.PickProjectPath=()=>path;
            Check(ui.Save(false,true),"save");
            ui.OpenFile(path);
            Check(Row().Volume.Value==55 && Wave(ui.mix).SequenceEqual(wav) && ui.UndoDepth==0,"reopen");
        } finally { File.Delete(path); }
        for(int i=0;i<515;i++) Row().Muted.Checked=!Row().Muted.Checked;
        Check(ui.UndoDepth==512,"bounded history");
        ui.ResetMix(new Mix(),null);
        for(int i=0;i<16;i++) Press("＋ MIDIトラック");
        Check(!ui.Command("＋ MIDIトラック").Enabled && ui.ProjectState.Midi.Tracks.Length==16,
            "UI channel limit");
        Press("Undo");
        Check(ui.Command("＋ MIDIトラック").Enabled,"UI channel release");
        ui.ResetMix(new Mix(),null);
        ui.Close();
        Console.WriteLine("PASS arrangement UI, four bars, track controls, history, stopped edits and DTM2");
    }
}
