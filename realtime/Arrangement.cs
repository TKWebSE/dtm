using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Dtm.MidiDomain;

sealed partial class Studio {
    GlassButton addMidi,appendClip,deleteClip,backEdit,nextEdit;
    Button midiImport,midiClear;
    readonly Label measure=new() { ForeColor=Theme.Text,Font=Theme.Small,Height=34,
        TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,AutoEllipsis=true };
    readonly FlowLayoutPanel arrangementBar=new(){Dock=DockStyle.Top,Height=44,
        BackColor=Theme.BaseTop,Padding=new Padding(8,2,0,0),WrapContents=false};
    TempoMap cachedTempo;
    TempoPoint[] cachedPoints;
    int BarTicks=>model.Meter.TicksPerBar(model.Tempo.Ppq);
    int BeatTicks=>BarTicks/model.Meter.Numerator;
    long FrameAt(long tick)=>model.Tempo.TickToFrame((int)Math.Clamp(tick,0,int.MaxValue));
    int ArrangementLength(int audio) {
        long last=audio;
        foreach(var c in model.Midi.Clips) last=Math.Max(last,FrameAt(c.Start+c.Length));
        return (int)Math.Clamp(last,1,UiLimit);
    }
    int SnapTick(long frame) {
        int tick=model.Tempo.FrameToTick(Math.Max(0,frame));
        int grid=Math.Max(1,model.Tempo.Ppq/4);
        return (int)Math.Min(int.MaxValue,((long)tick+grid/2)/grid*grid);
    }
    void SetupArrangement(Panel center) {
        center.Controls.Add(arrangementBar);
        addMidi=Tool(arrangementBar,"＋ MIDIトラック",()=>AddMidiTrack());
        addMidi.Primary=true;
        appendClip=Tool(arrangementBar,"＋ 4小節",AddMidiClip);
        deleteClip=Tool(arrangementBar,"クリップ削除",()=>DeleteMidi(false));
        backEdit=Tool(arrangementBar,"Undo",()=>Edit("undo"));
        nextEdit=Tool(arrangementBar,"Redo",()=>Edit("redo"));
        arrangementBar.Controls.Add(measure);
        arrangementBar.SizeChanged+=(_,_)=>measure.Width=Math.Max(50,arrangementBar.Width-nextEdit.Right-24);
        seek.MusicalRuler=DrawBeats;
    }
    void DrawBeats(Graphics g,Rectangle area) {
        if(model==null) return;
        long end=model.Tempo.FrameToTick(seek.Maximum);
        long step=BeatTicks;
        if(end/step>area.Width/48) step=BarTicks;
        while(end/step>Math.Max(1,area.Width/48)) step*=2;
        int right=area.Left;
        using var pen=new Pen(Theme.TextOff);
        for(long tick=0;tick<=end;tick+=step) {
            int x=area.Left+(int)(FrameAt(tick)*(double)area.Width/seek.Maximum);
            if(x<right) continue;
            g.DrawLine(pen,x,HeightOfMark(tick),x,seek.Height-1);
            if(x+46<=area.Right) Theme.Label(g,$"{tick/BarTicks+1}:{tick%BarTicks/BeatTicks+1}",
                Theme.MonoSmall,new Rectangle(x+2,4,65,17),Theme.TextDim,TextFormatFlags.Left);
            right=x+46;
        }
        int HeightOfMark(long tick)=>seek.Height-(tick%BarTicks==0?13:6);
    }
    void UpdateArrangement() {
        if(model==null || addMidi==null) return;
        bool edit=!Locked;
        int count=model.Midi.Tracks.Length;
        addMidi.Enabled=edit && count<16;
        appendClip.Enabled=edit && selectedTrack!=0;
        deleteClip.Enabled=edit && selectedClip!=0;
        backEdit.Enabled=undo.Enabled; nextEdit.Enabled=redo.Enabled;
        midiImport.Enabled=edit; midiClear.Enabled=edit && count>0;
        int tick=model.Tempo.FrameToTick(seek.Value);
        if(cachedTempo!=model.Tempo) {
            cachedTempo=model.Tempo;
            cachedPoints=cachedTempo.GetPoints();
        }
        int lo=0,hi=cachedPoints.Length;
        while(lo+1<hi) {
            int mid=(lo+hi)/2;
            if(cachedPoints[mid].Tick<=tick) lo=mid; else hi=mid;
        }
        var point=cachedPoints[lo];
        string info=Locked ? "停止してから編集してください" :
            count==16 ? "MIDI は16本まで" : "共有音源 · 64音";
        measure.Text=$"{tick/BarTicks+1}:{tick%BarTicks/BeatTicks+1}   {60000000.0/point.MicrosecondsPerQuarter:0.##} BPM   "+
            $"{model.Meter.Numerator}/{model.Meter.Denominator}    {info}    {Path.GetFileName(file)??"新規"}";
        if(Locked && !status.Text.StartsWith("  停止して")) status.Text="  停止してから編集してください  | "+status.Text;
        foreach(Control c in lanes.Controls) {
            if(c is MidiRow row) row.Sync(edit);
            if(c is TrackRow audio) {
                audio.Gain.Enabled=audio.Pan.Enabled=audio.SoloToggle.Enabled=audio.MuteToggle.Enabled=edit;
                audio.Remove.Enabled=edit && !Arranged;
            }
        }
    }
    void SelectMidi(int track,int clip) {
        selectedTrack=track; selectedClip=clip;
        if(track!=0) {
            pick=-1;
            foreach(var a in lanes.Controls.OfType<TrackRow>()) a.Selected=false;
        }
        UpdateArrangement();
        UpdateInfo();
    }
    void BuildMidiRows() {
        if(!model.Midi.Tracks.Any(t=>t.Id==selectedTrack)) selectedTrack=0;
        if(!model.Midi.Clips.Any(c=>c.TrackId==selectedTrack && c.Id==selectedClip)) selectedClip=0;
        foreach(var t in model.Midi.Tracks) lanes.Controls.Add(new MidiRow(this,t));
    }
    void ChangeMidi(MidiTables candidate,int track,int clip,bool rebuild=true) {
        if(Locked) return;
        model.ApplyMidi(candidate);
        mix.Plan=model.PlanForMix();
        CommitEdit();
        selectedTrack=track; selectedClip=clip;
        if(rebuild) RefreshTracks(); else UpdateTime();
    }
    internal void AddMidiTrack() {
        if(Locked) return;
        var data=model.Midi;
        int track=data.Next.Track,clip=data.Next.Clip;
        int start=SnapTick(frame);
        if(FrameAt(start+4L*BarTicks)>UiLimit) throw new InvalidDataException("時間上限を超えます。");
        var next=data.AddTrack("MIDI "+track).AddClip(track,start,4L*BarTicks);
        ChangeMidi(next,track,clip);
        var row=lanes.Controls.OfType<MidiRow>().Last();
        lanes.ScrollControlIntoView(row);
        row.Focus();
    }
    void AddMidiClip() {
        if(Locked || selectedTrack==0) return;
        int start=SnapTick(frame);
        var data=model.Midi;
        long span=4L*BarTicks;
        foreach(var c in data.Clips.Where(c=>c.TrackId==selectedTrack).OrderBy(c=>c.Start))
            if(start<c.Start+c.Length && start+span>c.Start) start=checked((int)(c.Start+c.Length));
        if(FrameAt(start+span)>UiLimit) throw new InvalidDataException("時間上限を超えます。");
        ChangeMidi(data.AddClip(selectedTrack,start,span),selectedTrack,data.Next.Clip);
    }
    internal void PlaceMidi(int id,int start,long length) {
        if(Locked) return;
        var data=model.Midi;
        var old=data.Clips.Single(c=>c.Id==id);
        if(old.Start==start && old.Length==length) return;
        if(length<1 || start<0 || length>int.MaxValue-start || FrameAt(start+length)>UiLimit ||
           data.Rows.Any(n=>n.ClipId==id && (long)n.Offset+n.Length>length))
            throw new InvalidDataException("時間上限を超えるか、ノートが切れるため変更できません。");
        var moved=old with {Start=start,Length=length};
        ChangeMidi(data with {Clips=data.Clips.Replace(old,moved)},old.TrackId,id);
    }
    void UpdateMidiTrack(int id,Func<MidiTrackRow,MidiTrackRow> edit) {
        if(Locked) return;
        var data=model.Midi;
        var old=data.Tracks.Single(t=>t.Id==id);
        var next=edit(old);
        if(old==next) return;
        ChangeMidi(data with {Tracks=data.Tracks.Replace(old,next)},id,
            id==selectedTrack?selectedClip:0,false);
    }
    void DeleteMidi(bool track) {
        if(Locked || selectedTrack==0 || (!track && selectedClip==0)) return;
        var data=model.Midi;
        var ids=data.Clips.Where(c=>track?c.TrackId==selectedTrack:c.Id==selectedClip)
            .Select(c=>c.Id).ToHashSet();
        if((track || data.Rows.Any(n=>ids.Contains(n.ClipId))) &&
           MessageBox.Show(this,track?"MIDIトラックと全クリップを削除しますか？":"含まれるノートも削除しますか？",
             Theme.AppName,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        ChangeMidi(data with {
            Tracks=track?data.Tracks.RemoveAll(t=>t.Id==selectedTrack):data.Tracks,
            Clips=data.Clips.RemoveAll(c=>ids.Contains(c.Id)),
            Rows=data.Rows.RemoveAll(n=>ids.Contains(n.ClipId))
        },track?0:selectedTrack,0);
    }
    bool CancelMidiDrag()=>lanes.Controls.OfType<MidiRow>().Any(r=>r.CancelDrag());
}
