using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dtm.Editing;
using Dtm.MidiDomain;

sealed partial class Studio {
    // Retain references to immutable PCM. Gain/flags are values. Pan stays with
    // the live track across undo; selection, transport and scroll are not edits.
    sealed record Channel(Track Track,int Gain,bool Mute,bool Solo);
    sealed record State(Channel[] Channels,Clip[] Audio,MidiTables Midi,TempoMap Tempo,Meter Meter,int Meta);
    readonly List<State> undoStates=new(), redoStates=new();
    State committed;
    int selectedTrack,selectedClip;
    bool Locked=>player.Running || player.Pending;
    internal int UndoDepth=>undoStates.Count;
    internal ProjectModel ProjectState=>model;
    internal int MidiSelection=>selectedClip;
    internal int MidiTrackSelection=>selectedTrack;

    State CaptureState()=>new(mix.Select(t=>new Channel(t,t.Gain,t.Mute,t.Solo)).ToArray(),
        model.Audio.Clips.ToArray(),model.Midi,model.Tempo,model.Meter,model.SkippedMetaEvents);

    void ResetHistory() {
        selectedTrack=selectedClip=0;
        clips.SelectedIndex=-1;
        undoStates.Clear(); redoStates.Clear();
        committed=CaptureState();
    }
    void CommitEdit() {
        undoStates.Add(committed);
        if(undoStates.Count>512) undoStates.RemoveAt(0);
        redoStates.Clear();
        committed=CaptureState();
        // Bound unique retained source bytes independently of the entry count.
        var seen=new HashSet<Track>();
        long bytes=0;
        for(int i=undoStates.Count;i>=0;i--) {
            foreach(var c in (i==undoStates.Count?committed:undoStates[i]).Channels)
                if(seen.Add(c.Track)) bytes+=c.Track.Audio.Length;
            if(bytes>2L*Mix.Limit) { undoStates.RemoveRange(0,i+1); break; }
        }
        dirty=true;
    }
    void RestoreEdit(bool back) {
        if(Locked) return;
        var from=back?undoStates:redoStates;
        if(from.Count==0) return;
        var state=from[^1];
        var next=new Mix();
        foreach(var c in state.Channels) next.Add(c.Track);
        var restored=new ProjectModel(next,state.Tempo,state.Audio){NeedsNewFile=model.NeedsNewFile};
        var tables=state.Midi with {Next=state.Midi.Next.Merge(model.Midi.Next)};
        restored.ApplyMidi(tables,state.Tempo,state.Meter,state.Meta);
        next.Plan=restored.PlanForMix();
        foreach(var c in state.Channels) {
            c.Track.Gain=c.Gain;
            c.Track.Mute=c.Mute;
            c.Track.Solo=c.Solo;
        }
        (back?redoStates:undoStates).Add(committed);
        from.RemoveAt(from.Count-1);
        mix=next; model=restored; committed=CaptureState(); dirty=true;
        RefreshTracks();
    }
    // Faders report intermediate values while dragging. Commit only the final value.
    void WatchGain(Fader f,Action<int> apply) {
        bool moving=false;
        int start=f.Value;
        f.MouseDown+=(_,e)=>{ if(e.Button==System.Windows.Forms.MouseButtons.Left) { moving=true; start=f.Value; } };
        f.ValueChanged+=(_,_)=>{ if(!moving && !Locked) apply(f.Value); };
        void Finish() {
            if(!moving) return;
            moving=false;
            if(Locked) { f.Value=start; return; }
            if(start!=f.Value) apply(f.Value);
        }
        f.MouseUp+=(_,_)=>Finish();
        f.MouseCaptureChanged+=(_,_)=>{ if(!f.Capture) Finish(); };
    }
}
