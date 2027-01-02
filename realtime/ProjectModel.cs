using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Dtm.Editing;
using Dtm.MidiDomain;

readonly record struct ScheduledNote(int Id,Note Note,long Start,long End) {
    public double Gain { get; init; }=1;
    public int Track { get; init; }
    public int TrackId { get; init; }
    public int NoteId { get; init; }
    public int Channel => Note.Channel;
}
readonly record struct Source(int Channels,ImmutableArray<byte> Data) {
    public long Frames => Data.Length/(2*Channels);
    public short Sample(long frame,int channel) =>
        BitConverter.ToInt16(Data.AsSpan(checked((int)(frame*2*Channels))+2*(channel%Channels),2));
}
readonly record struct Region(Clip Clip,int Track,Source Source);
sealed record RenderSnapshot(long Frames,ImmutableArray<Region> Regions,ImmutableArray<ScheduledNote> Events,TempoMap Tempo,bool MidiSolo=false);

// Only the editor mutates the timeline. Freeze source bytes once per session.
sealed class ProjectModel {
    public const int PlaybackLimit=Mix.Limit/2;
    public static int PlaybackFrames(long frames) =>
        frames is >=0 and <=PlaybackLimit ? (int)frames : throw new InvalidDataException("Playback timeline too long");
    public readonly Timeline Audio=new(48000);
    public TempoMap Tempo { get; private set; }
    public Meter Meter { get; private set; }=new(4,4);
    public int SkippedMetaEvents { get; private set; }
    public MidiTables Midi { get; private set; }=MidiTables.Empty;
    public IReadOnlyList<Note> Notes { get; private set; }=ImmutableArray<Note>.Empty;
    public bool NeedsNewFile { get; internal set; }

    public void ReplaceMidi(TempoMap map,Note[] notes,Meter meter=null,int skipped=0) {
        meter??=new Meter(4,4);
        var next=MidiTables.Split(notes,meter.TicksPerBar(map.Ppq),Midi.Next);
        ApplyMidi(next,map,meter,skipped);
    }
    public void CopyMidiFrom(ProjectModel source) {
        ApplyMidi(source.Midi,source.Tempo,source.Meter,source.SkippedMetaEvents);
        NeedsNewFile=source.NeedsNewFile;
    }
    public void ChangeBpm(decimal bpm) {
        if(Tempo.GetPoints().Length!=1) throw new InvalidDataException("複数テンポは変更できません。");
        ApplyMidi(Midi,new TempoMap(Tempo.Ppq,48000,new[]{TempoPoint.FromBpm(0,bpm)}),Meter,SkippedMetaEvents);
    }
    public void ApplyMidi(MidiTables candidate) => ApplyMidi(candidate,Tempo,Meter,SkippedMetaEvents);
    public void ApplyMidi(MidiTables candidate,TempoMap map,Meter meter,int skipped) {
        if(skipped<0 || skipped>SmfReader.MaxEvents || map.SampleRate!=48000)
            throw new InvalidDataException("MIDI metadata");
        var notes=candidate.Expand(meter.TicksPerBar(map.Ppq));
        var plan=Compile(candidate,notes,map);
        PlaybackFrames(plan.Frames);
        if(!plan.Events.IsEmpty) _=new MidiRenderer(plan,0);
        // Restoring a prior snapshot must never rewind the ID allocator.
        Midi=candidate with {Next=candidate.Next.Merge(Midi.Next)};
        Notes=notes;
        Tempo=map;
        Meter=meter;
        SkippedMetaEvents=skipped;
    }
    public RenderSnapshot PlanForMix() => Custom || Edited || Midi.Tracks.Length!=0 ? Compile() : null;
    readonly Dictionary<string,Source> sources=new();
    readonly Dictionary<string,int> tracks=new();
    readonly int baseline;
    public long Frames => Notes.Count==0 ? Audio.Length : Compile().Frames;
    public bool Edited => Audio.EvictedCount+Audio.UndoCount>baseline;
    public bool Undo() => Edited && Audio.Undo();
    public readonly bool Custom;
    public int AssetCount => sources.Count;
    public Source Asset(int index) => sources["S"+(index+1)];
    public ProjectModel(Mix mix,TempoMap tempo=null,Clip[] restored=null) {
        Tempo=tempo ?? new TempoMap(960,48000,new[]{TempoPoint.FromBpm(0,120)});
        if(Tempo.SampleRate!=48000) throw new InvalidDataException("Tempo sample rate");
        long bytes=0;
        if(mix.Count>16) throw new InvalidDataException("Track limit");
        for(int i=0;i<mix.Count;i++) {
            var t=mix[i];
            if(t.Channels is not (1 or 2) || t.Audio==null || t.Audio.Length==0 ||
               t.Audio.Length%(2*t.Channels)!=0 || (bytes+=t.Audio.Length)>Mix.Limit)
                throw new InvalidDataException("PCM format or size");
            string track="T"+(i+1),source="S"+(i+1);
            sources.Add(source,new Source(t.Channels,ImmutableArray.CreateRange(t.Audio)));
            tracks.Add(track,i);
            if(restored==null) Audio.Add(new Clip("C"+(i+1),track,source,t.Frames,0,0,t.Frames));
        }
        if(restored!=null) {
            foreach(var c in restored) Audio.Add(c);
            Custom=restored.Length!=mix.Count;
            for(int i=0;i<mix.Count;i++) {
                var c=restored.SingleOrDefault(x=>x.Id=="C"+(i+1));
                if(c==null || c.TrackId!="T"+(i+1) || c.SourceId!="S"+(i+1) ||
                   c.Start!=0 || c.Offset!=0 || c.Length!=mix[i].Frames ||
                   c.Gain!=1 || c.FadeIn!=0 || c.FadeOut!=0) Custom=true;
            }
        }
        baseline=Audio.UndoCount;
    }
    public RenderSnapshot Compile() => Compile(Midi,Notes,Tempo);
    RenderSnapshot Compile(MidiTables tables,IReadOnlyList<Note> notes,TempoMap map) {
        var regions=ImmutableArray.CreateBuilder<Region>();
        foreach(var clip in Audio.Clips.OrderBy(c=>c.Start).ThenBy(c=>c.Id,StringComparer.Ordinal)) {
            if(!tracks.TryGetValue(clip.TrackId,out int track) ||
               !sources.TryGetValue(clip.SourceId,out var source) || source.Frames!=clip.SourceLength ||
               clip.Offset>source.Frames-clip.Length || clip.End>Audio.MaxEnd)
                throw new InvalidDataException("Clip source or track mismatch");
            regions.Add(new Region(clip,track,source));
        }

        long length=Audio.Length;
        var events=ImmutableArray.CreateBuilder<ScheduledNote>();
        bool solo=tables.Tracks.Any(t=>t.Solo);
        var trackIndex=tables.Tracks.Select((t,i)=>(t.Id,i)).ToDictionary(x=>x.Id,x=>x.i);
        var clipTracks=tables.Clips.ToDictionary(c=>c.Id,c=>c.TrackId);
        var until=new int[16,128];
        foreach(int index in Enumerable.Range(0,notes.Count).OrderBy(i=>notes[i].StartTick)) {
            var note=notes[index];
            // Sub-frame tick overlap can disappear after rounding. Also check the
            // original musical interval before the renderer checks frame intervals.
            if(until[note.Channel,note.Pitch]>note.StartTick)
                throw new InvalidDataException("同一チャンネル・音高のノートが重なっています。");
            until[note.Channel,note.Pitch]=note.EndTick;
            var row=tables.Rows[index];
            int id=clipTracks[row.ClipId];
            var lane=tables.Tracks[trackIndex[id]];
            long start=map.TickToFrame(note.StartTick);
            long end=Math.Max(checked(start+1),map.TickToFrame(note.EndTick));
            if(end>Audio.MaxEnd) throw new InvalidDataException("Note outside timeline");
            length=Math.Max(length,checked(end+MidiRenderer.Tail));
            events.Add(new ScheduledNote(events.Count,note,start,end) {
                Gain=lane.Mute || (solo && !lane.Solo) ? 0 : lane.Gain/100.0,
                Track=trackIndex[id],TrackId=id,NoteId=row.Id
            });
        }
        return new RenderSnapshot(length,regions.ToImmutable(),events.ToImmutable(),map,solo);
    }
}
