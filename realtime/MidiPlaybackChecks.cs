using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Dtm.MidiDomain;

static class MidiPlaybackChecks {
    static void Check(bool ok,string what) {
        if(!ok) throw new Exception("MIDI: "+what);
    }
    static byte[] Export(Mix mix) {
        using var stream=new MemoryStream();
        using var writer=new BinaryWriter(stream);
        mix.Render(writer,0);
        return stream.ToArray();
    }
    static Mix Prepare(params Note[] notes) {
        var mix=new Mix();
        var model=new ProjectModel(mix);
        model.ReplaceMidi(model.Tempo,notes);
        mix.Plan=model.Compile();
        return mix;
    }
    static short Sample(byte[] wav,int i) => BitConverter.ToInt16(wav,44+4*i);

    public static void Run() {
        var n=new Note(69,127,12,96,3);
        var mix=Prepare(n);
        Check(mix.Frames==3180 && mix.Plan.Events[0].Channel==3 && mix.Plan.Events[0].Track==0,"clock");
        byte[] wav=Export(mix);
        Check(wav.Length==44+4*3180,"tail duration");
        for(int i=0;i<mix.Frames;i++) {
            int age=i-300;
            double envelope=age<0 ? 0 : Math.Min(1,Math.Min(age/240.0,(3180-i)/480.0));
            double reference=4096*Math.Sin(2*Math.PI*440*age/48000)*envelope;
            Check(Math.Abs(reference-Sample(wav,i))<=1,"sample timing/level");
        }
        Check(Sample(wav,2791)!=0,"release");
        var combined=new Mix{new Track{Name="pcm",Channels=1,Audio=new byte[8000]}};
        BitConverter.TryWriteBytes(combined[0].Audio.AsSpan(1200), (short)1000);
        var audio=new ProjectModel(combined);
        audio.ReplaceMidi(audio.Tempo,new[]{n});
        combined.Plan=audio.PlanForMix();
        Check(combined.Frames==4000 && Sample(Export(combined),600)==1000+Sample(wav,600),"sum");
        combined[0].Solo=true;
        Check(Sample(Export(combined),600)==1000,"audio solo suppresses synth");
        combined[0].Solo=false;
        var candidate=new Blocks(combined,0);
        var referencePlayer=new Blocks(combined,0);
        var left=new float[1400];
        var right=new float[1400];
        candidate.Read(left); referencePlayer.Read(right);
        combined[0].Solo=true;
        combined[0].Gain=201;
        try { candidate.Publish(combined); throw new Exception("invalid update accepted"); }
        catch(InvalidDataException) { }
        candidate.Read(left); referencePlayer.Read(right);
        Check(left.SequenceEqual(right) && right.Any(x=>x!=0) &&
            candidate.ActiveVoices==referencePlayer.ActiveVoices &&
            candidate.Position(1400)==referencePlayer.Position(1400),"rejected update changed playback");
        combined[0].Solo=false;
        try { new Blocks(combined,0); throw new Exception("gain validation"); }
        catch(InvalidDataException) { }
        var edge=Prepare(new Note(69,127,0,256),new Note(69,127,256,1));
        var b=new Blocks(edge,0);
        var buffer=new float[512];
        for(int i=0;i<25;i++) b.Read(buffer);
        Check(b.ActiveVoices==1,"event at right edge");
        b.Read(buffer);
        Check(b.ActiveVoices==2,"off before retrigger");
        b.Read(buffer);
        Check(b.ActiveVoices==0,"tail ended");
        var fast=new ProjectModel(new Mix(),new TempoMap(32767,48000,new[]{new TempoPoint(0,1)}));
        fast.ReplaceMidi(fast.Tempo,new[]{new Note(69,127,0,1)});
        var minimum=new Mix{Plan=fast.Compile()};
        Check(minimum.Frames==481 && Sample(Export(minimum),15)!=0,"one frame gate");

        b=new Blocks(mix,0);
        b.Read(buffer);
        Check(b.ActiveVoices==0,"before start");
        b.Seek(600); b.Read(buffer);
        Check(b.ActiveVoices==1 && buffer.Any(x=>x!=0),"held seek");
        b.Seek(2800); b.Read(buffer);
        Check(b.ActiveVoices==0 && buffer[^1]==0,"no historical tails");
        for(int i=0;i<200;i++) {
            b.Seek(300); b.Read(buffer); b.Position((i+4)*256);
            Check(b.ActiveVoices==1,"repeated seek");
        }
        long allocated=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<300;i++) {
            b.Seek(i%2==0?300:800); b.Read(buffer); b.Position((i+204)*256);
        }
        Check(GC.GetAllocatedBytesForCurrentThread()==allocated,"callback allocation");
        Check(Export(mix).SequenceEqual(wav),"independent output");

        // Numeric stress fixture only. Never sent to an audio device.
        var pressure=Enumerable.Range(0,65).Select(i=>new Note(69+i/16,127,0,100,i%16)).ToArray();
        var max=Prepare(pressure[..64]);
        var full=new Blocks(max,0);
        full.Read(buffer);
        Check(full.ActiveVoices==64 && buffer.All(x=>float.IsFinite(x) && x>=-1 && x<1),"polyphony");
        foreach(var invalid in new[]{pressure,new[]{n,n}}) {
            try { Prepare(invalid); throw new Exception("model voice rejection missing"); }
            catch(InvalidDataException) { }
            // Test playback admission independently of the model validation above.
            var uncheckedPlan=max.Plan with {
                Events=System.Collections.Immutable.ImmutableArray.CreateRange(
                    invalid.Select((v,i)=>new ScheduledNote(i,v,0,2500)))
            };
            try { new Blocks(new Mix{Plan=uncheckedPlan},0); throw new Exception("voice rejection missing"); }
            catch(InvalidDataException) { }
        }
        UI();
        Console.WriteLine("PASS MIDI-only, mixed WAV, 440 Hz oracle, release, seek, capacity, UI, DTM2");
    }

    static void UI() {
        var dir=Directory.CreateTempSubdirectory();
        string mid=Path.Combine(dir.FullName,"one.mid"),path=Path.Combine(dir.FullName,"one.dtm2");
        try {
            var tempo=new TempoMap(480,48000,new[]{new TempoPoint(0,500000),new TempoPoint(240,750000)});
            var smf=SmfWriter.Write(tempo,new Meter(6,8),new[]{new Note(69,100,0,480,2)});
            // Add one ignored track-name event to the type-0 chunk.
            byte[] input=[..smf[..22],0,255,3,1,65,..smf[22..]];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(input.AsSpan(18),input.Length-22);
            Check(SmfReader.Read(input).SkippedMetaEvents==1,"SMF fixture");
            File.WriteAllBytes(mid,input);
            var mock=new NullDevice();
            using var player=new Player(()=>mock);
            using var ui=new Studio(player);
            ui.PickMidiPath=()=>mid;
            ui.PickProjectPath=()=>path;
            ui.Show();
            if(!ui.SideOpen) ui.ToggleSide(); Application.DoEvents();
            void Press(string text) {
                var button=ui.Everything(ui).OfType<Button>().Single(x=>x.Text==text);
                Check(button.Enabled && button.Visible && button.Right<=button.Parent.ClientSize.Width,"button");
                button.PerformClick();
            }
            void MeterDisplay() {
                Check(ui.Everything(ui).OfType<ComboBox>()
                    .Any(c=>c.Text.Contains("6/8") && c.Text.Contains("メタ 1 件除外")),"meter display");
            }
            Press("MIDI 読込");
            MeterDisplay();
            Check(ui.mix.Count==0 && ui.mix.Frames==30480,"UI MIDI-only");
            Press("再生 / 停止");
            var block=new float[514];
            mock.Source.Read(block);
            Check(mock.Source.ActiveVoices==1 && block.Any(x=>x!=0),"UI start");
            Press("再生 / 停止");
            Check(mock.Disposed && mock.Source.ActiveVoices==0,"UI stop");
            var wav=Export(ui.mix);
            Press("保存");
            ui.ResetMix(new Mix(),null);
            ui.OpenFile(path);
            MeterDisplay();
            var restored=Dtm2.Load(path).Model;
            Check(restored.Meter.Numerator==6 && restored.Meter.Denominator==8 &&
                restored.SkippedMetaEvents==1 && restored.Tempo.GetPoints().Length==2,"meter roundtrip");
            Check(ui.mix.Plan.Tempo.Ppq==480 && ui.mix.Plan.Events[0].Channel==2,"metadata");
            Check(wav.SequenceEqual(Export(ui.mix)),"MIDI DTM2");
            var source=new Blocks(ui.mix,0);
            for(int p=0;p<ui.mix.Frames;p+=257) {
                source.Read(block);
                for(int i=0;i<257 && p+i<ui.mix.Frames;i++)
                    Check(MathF.Round(block[i*2]*32768)==Sample(wav,p+i),"block invariance");
            }
            var plain=new Mix{new Track{Name="plain.wav",Channels=1,Audio=new byte[2048]}};
            ui.ResetMix(plain,null);
            Press("MIDI 読込");
            ui.Jump(300); ui.Edit("split"); ui.Edit("undo");
            Check(plain.Plan.Events.Length==1 && plain.Frames==30480,"plain audio after undo");
            var prior=plain.Plan;
            try {
                ui.SetMidi(tempo,new[]{new Note(69,80,0,100),new Note(69,80,0,100)});
                throw new Exception("bad import accepted");
            } catch(InvalidDataException) { Check(ReferenceEquals(prior,plain.Plan),"import rollback"); }
            MeterDisplay();
            ui.ResetMix(new Mix(),null);
            ui.Close();
        } finally { File.Delete(mid); File.Delete(path); dir.Delete(); }
    }
}
