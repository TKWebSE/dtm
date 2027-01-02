using System;
using System.IO;
using System.Linq;
using System.Collections.Immutable;
using System.Text;
using System.Security.Cryptography;
using Dtm.Editing;
using Dtm.MidiDomain;

// Little endian, embedded PCM only. Neither display names nor IDs are paths.
static class Dtm2 {
    const int Magic=0x324d5444, Version=3;
    static readonly UTF8Encoding Utf8=new(false,true);
    static void Check(bool ok) {
        if(!ok) throw new InvalidDataException("DTM2 の形式、範囲または検査値が不正です。");
    }
    static int Count(BinaryReader r,int max) {
        int n=r.ReadInt32();
        Check(n>=0 && n<=max);
        return n;
    }
    internal static void ValidateName(string value) {
        Check(!string.IsNullOrWhiteSpace(value) && value!="." && value!=".." &&
            value.IndexOfAny(Path.GetInvalidFileNameChars())<0 && Utf8.GetByteCount(value)<=1024);
    }
    static string Text(BinaryReader r) {
        int n=Count(r,1024);
        var data=r.ReadBytes(n);
        Check(data.Length==n);
        string value=Utf8.GetString(data);
        ValidateName(value);
        return value;
    }
    static void Text(BinaryWriter w,string value) {
        ValidateName(value);
        var data=Utf8.GetBytes(value);
        w.Write(data.Length); w.Write(data);
    }
    static void CheckPath(string path) {
        Check(string.Equals(Path.GetExtension(path),".dtm2",StringComparison.OrdinalIgnoreCase)
            && !Path.GetFullPath(path).AsSpan(3).Contains(':'));
    }
    static void Validate(RenderSnapshot plan,int tracks) {
        ProjectModel.PlaybackFrames(plan.Frames);
        // Use the playback allocator itself before publishing or replacing a project.
        if(!plan.Events.IsEmpty) _=new MidiRenderer(plan,0);
        Check(plan.Regions.Length<=128 && (tracks==0)==plan.Regions.IsEmpty &&
            plan.Regions.Sum(x=>x.Clip.Length)<=ProjectModel.PlaybackLimit);
    }
    static void Write(FileStream stream,Mix mix,ProjectModel model) {
        var plan=model.Compile();
        Validate(plan,mix.Count);
        using var w=new BinaryWriter(stream,Utf8,true);
        w.Write(Magic); w.Write(Version); w.Write(new byte[32]);
        w.Write(48000); w.Write(model.Tempo.Ppq);
        model.Meter.TicksPerBar(model.Tempo.Ppq);
        w.Write(model.Meter.Numerator); w.Write(model.Meter.Denominator);
        w.Write(model.SkippedMetaEvents);
        var points=model.Tempo.GetPoints();
        w.Write(points.Length);
        foreach(var p in points) { w.Write(p.Tick); w.Write(p.MicrosecondsPerQuarter); }
        w.Write(0); // Legacy flat notes. Only the v3 tables are authoritative.
        Check(mix.Count==model.AssetCount && mix.Count<=16);
        w.Write(mix.Count);
        for(int i=0;i<mix.Count;i++) {
            var track=mix[i];
            var source=model.Asset(i);
            Check(source.Channels==track.Channels && source.Data.AsSpan().SequenceEqual(track.Audio));
            Check(track.Gain is >=0 and <=200 && track.Pan is >=-100 and <=100);
            Text(w,"T"+(i+1)); Text(w,track.Name);
            w.Write(track.Gain); w.Write(track.Pan); w.Write((track.Mute?1:0)|(track.Solo?2:0));
            Text(w,"S"+(i+1)); w.Write(track.Channels); w.Write(source.Frames);
            w.Write(source.Data.Length); w.Write(SHA256.HashData(source.Data.AsSpan()));
            w.Write(source.Data.AsSpan());
        }
        w.Write(plan.Regions.Length);
        foreach(var item in plan.Regions) {
            var c=item.Clip;
            Text(w,c.Id); Text(w,c.TrackId); Text(w,c.SourceId);
            w.Write(c.SourceLength); w.Write(c.Start); w.Write(c.Offset); w.Write(c.Length);
            w.Write(c.Gain); w.Write(c.FadeIn); w.Write(c.FadeOut);
            w.Write(c.EnvelopeStart); w.Write(c.EnvelopeEnd);
        }
        WriteMidi(w,model.Midi);
        w.Flush();
        stream.Position=40;
        byte[] hash=SHA256.HashData(stream);
        stream.Position=8;
        w.Write(hash); w.Flush();
        stream.Flush(true);
    }

    static void WriteMidi(BinaryWriter w,MidiTables data) {
        w.Write(data.Next.Track); w.Write(data.Next.Clip); w.Write(data.Next.Note);
        w.Write(data.Tracks.Length);
        foreach(var t in data.Tracks) {
            w.Write(t.Id); Text(w,t.Name); w.Write(t.Channel); w.Write(t.Gain);
            w.Write((t.Mute?1:0)|(t.Solo?2:0));
        }
        w.Write(data.Clips.Length);
        foreach(var c in data.Clips) {
            w.Write(c.Id); w.Write(c.TrackId); w.Write(c.Start); w.Write(c.Length);
        }
        w.Write(data.Rows.Length);
        foreach(var n in data.Rows) {
            w.Write(n.Id); w.Write(n.ClipId); w.Write(n.Offset);
            w.Write(n.Length); w.Write(n.Pitch); w.Write(n.Velocity);
        }
    }
    static MidiTables ReadMidi(BinaryReader r) {
        var next=new MidiIds(r.ReadInt32(),r.ReadInt32(),r.ReadInt32());
        var tracks=new MidiTrackRow[Count(r,16)];
        for(int i=0;i<tracks.Length;i++) {
            int id=r.ReadInt32();
            string name=Text(r);
            int channel=Count(r,15),gain=Count(r,200),flags=Count(r,3);
            tracks[i]=new(id,name,channel,gain,(flags&1)!=0,(flags&2)!=0);
        }
        var clips=new MidiClipRow[Count(r,MidiTables.Limit)];
        for(int i=0;i<clips.Length;i++) clips[i]=new(r.ReadInt32(),r.ReadInt32(),r.ReadInt32(),r.ReadInt64());
        var rows=new MidiNoteRow[Count(r,MidiTables.Limit)];
        for(int i=0;i<rows.Length;i++) rows[i]=new(r.ReadInt32(),r.ReadInt32(),r.ReadInt32(),
            r.ReadInt32(),r.ReadInt32(),r.ReadInt32());
        return new(next,tracks.ToImmutableArray(),clips.ToImmutableArray(),rows.ToImmutableArray());
    }

    static Clip ReadClip(BinaryReader r) {
        string id=Text(r), track=Text(r), source=Text(r);
        long total=r.ReadInt64(), start=r.ReadInt64(), offset=r.ReadInt64(), length=r.ReadInt64();
        double gain=r.ReadDouble();
        long fadeIn=r.ReadInt64(),fadeOut=r.ReadInt64(),lo=r.ReadInt64(),hi=r.ReadInt64();
        Check(total>0 && total<=ProjectModel.PlaybackLimit && lo>=0 && lo<=offset &&
            offset<hi && hi<=total && length>0 && length<=hi-offset);
        // Reconstruct the original envelope, then slice without restarting fades.
        var full=new Clip(id,track,source,total,0,lo,hi-lo).WithGain(gain).WithFades(fadeIn,fadeOut);
        return full.Slice(id,offset-lo,offset-lo+length).Place(id,track,start);
    }

    public static (Mix Mix,ProjectModel Model) Load(string path) {
        CheckPath(path);
        using var stream=File.OpenRead(path);
        return Read(stream);
    }

    static (Mix Mix,ProjectModel Model) Read(FileStream stream) {
        stream.Position=0;
        using var r=new BinaryReader(stream,Utf8,true);
        Check(stream.Length<=Mix.Limit+4*1024*1024 && r.ReadInt32()==Magic);
        int version=r.ReadInt32();
        Check(version is 1 or 2 or Version);
        var hash=r.ReadBytes(32);
        Check(hash.AsSpan().SequenceEqual(SHA256.HashData(stream)));
        stream.Position=40;
        Check(r.ReadInt32()==48000);
        int ppq=r.ReadInt32();
        var meter=version==1 ? new Meter(4,4) : new Meter(r.ReadInt32(),r.ReadInt32());
        meter.TicksPerBar(ppq);
        int skipped=version==1 ? 0 : Count(r,SmfReader.MaxEvents);
        var points=new TempoPoint[Count(r,65536)];
        for(int i=0;i<points.Length;i++) points[i]=new TempoPoint(r.ReadInt32(),r.ReadInt32());
        var tempo=new TempoMap(ppq,48000,points);
        var notes=new Note[Count(r,version==Version ? 0 : MidiTables.Limit)];
        for(int i=0;i<notes.Length;i++)
            notes[i]=new Note(r.ReadInt32(),r.ReadInt32(),r.ReadInt32(),r.ReadInt32(),r.ReadInt32());
        var mix=new Mix();
        int tracks=Count(r,16),budget=Mix.Limit;
        for(int i=0;i<tracks;i++) {
            Check(Text(r)=="T"+(i+1));
            var t=new Track{Name=Text(r),Gain=Count(r,200),Pan=r.ReadInt32()};
            int flags=Count(r,3);
            t.Mute=(flags&1)!=0; t.Solo=(flags&2)!=0;
            Check(t.Pan is >=-100 and <=100 && Text(r)=="S"+(i+1));
            t.Channels=r.ReadInt32();
            long frames=r.ReadInt64();
            int size=Count(r,budget);
            Check(t.Channels is 1 or 2 && size>0 && size%(2*t.Channels)==0 && frames==size/(2*t.Channels));
            var digest=r.ReadBytes(32);
            t.Audio=r.ReadBytes(size);
            Check(t.Audio.Length==size && digest.AsSpan().SequenceEqual(SHA256.HashData(t.Audio)));
            mix.Add(t); budget-=size;
        }
        var clips=new Clip[Count(r,128)];
        for(int i=0;i<clips.Length;i++) clips[i]=ReadClip(r);
        var tables=version==Version ? ReadMidi(r) : MidiTables.Split(notes,meter.TicksPerBar(ppq),MidiTables.Empty.Next);
        Check(stream.Position==stream.Length);
        var model=new ProjectModel(mix,tempo,clips) {NeedsNewFile=version!=Version};
        model.ApplyMidi(tables,tempo,meter,skipped);
        var plan=model.Compile();
        Validate(plan,mix.Count);
        if(model.Custom || !model.Midi.Tracks.IsEmpty) mix.Plan=plan;
        return (mix,model);
    }

    public static void Save(string path,Mix mix,ProjectModel model,bool replace) {
        CheckPath(path);
        if(replace && model.NeedsNewFile)
            throw new IOException("旧形式からの移行は新しいファイルへの別名保存が必要です。");
        string temp=path+"."+Guid.NewGuid()+".tmp";
        using var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
        try {
            Write(stream,mix,model);
            Read(stream); // Reparse the flushed temporary file before publication.
            stream.Dispose();
            if(replace) {
                // Refuse to replace legacy, damaged or future-version projects.
                Check(!Load(path).Model.NeedsNewFile);
                if(Project.SameContents(path,temp)) File.Delete(temp);
                else File.Replace(temp,path,path+"."+Guid.NewGuid()+".bak");
            } else File.Move(temp,path);
            model.NeedsNewFile=false;
        } catch {
            stream.Dispose();
            File.Delete(temp);
            throw;
        }
    }
}
