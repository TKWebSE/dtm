using System;
using System.Collections.Generic;
using System.IO;
using Dtm.SynthDomain;

// One instance per playback/export. Construction and validation run off the
// audio thread. Slots index held notes for bounded seek reconstruction.
sealed class MidiRenderer {
    const int Voices=64;
    public const int Tail=480;
    readonly BasicSynth synth=new(48000,Voices,Waveform.Sine,5,10,.125);
    readonly float[] mono=new float[512];
    readonly record struct Command(long Frame,bool On,ScheduledNote Item);
    readonly Command[] commands;
    readonly List<ScheduledNote>[] slots=new List<ScheduledNote>[Voices];
    int next;
    float level=1,target=1;
    int ramp;
    public void InitializeLevel(bool muted) => level=target=muted?0:1;
    public int Active => synth.ActiveVoiceCount;

    public MidiRenderer(RenderSnapshot plan,int start) {
        commands=new Command[2*plan.Events.Length];
        var heldUntil=new long[16,128];
        int k=0;
        foreach(var item in plan.Events) {
            var note=item.Note;
            if(heldUntil[note.Channel,note.Pitch]>item.Start)
                throw new InvalidDataException("同一チャンネル・音高のノートが重なっています。");
            heldUntil[note.Channel,note.Pitch]=item.End;
            int i=0;
            while(i<Voices && slots[i]!=null && slots[i][^1].End+Tail>item.Start) i++;
            if(i==Voices) throw new InvalidDataException("余韻を含めて同時64音までです。");
            (slots[i]??=new()).Add(item);
            commands[k++]=new(item.Start,true,item);
            commands[k++]=new(item.End,false,item);
        }
        Array.Sort(commands,(a,b)=>a.Frame!=b.Frame ? a.Frame.CompareTo(b.Frame) :
            a.On!=b.On ? a.On.CompareTo(b.On) : a.Item.Id.CompareTo(b.Item.Id));
        Seek(start);
    }

    void Start(ScheduledNote item) {
        var n=item.Note;
        if(!synth.NoteOn(n.Pitch,n.Velocity,n.Channel,item.Gain))
            throw new InvalidOperationException("MIDI voice admission failed");
    }
    public void Stop() {
        synth.AllNotesOff();
        synth.Reset();
        next=commands.Length;
    }
    public void Seek(long frame) {
        synth.AllNotesOff();
        synth.Reset(frame);
        int lo=0,hi=commands.Length;
        while(lo<hi) {
            int mid=(lo+hi)/2;
            if(commands[mid].Frame<frame) lo=mid+1; else hi=mid;
        }
        next=lo;
        // Chase held notes with a new attack. Do not chase old release tails.
        foreach(var slot in slots) {
            if(slot==null) break;
            lo=0; hi=slot.Count;
            while(lo<hi) {
                int mid=(lo+hi)/2;
                if(slot[mid].Start<frame) lo=mid+1; else hi=mid;
            }
            if(lo>0 && slot[lo-1].End>frame) Start(slot[lo-1]);
        }
        // Releases exactly on the seek boundary belong to the discarded state.
        while(next<commands.Length && commands[next].Frame==frame && !commands[next].On) next++;
    }

    public void Add(Span<float> stereo,int frames,bool muted) {
        float goal=muted?0:1;
        if(target!=goal) { target=goal; ramp=480; }
        int done=0;
        while(done<frames) {
            while(next<commands.Length && commands[next].Frame==synth.Position) {
                var command=commands[next++];
                var n=command.Item.Note;
                if(command.On) Start(command.Item);
                else if(!synth.NoteOff(n.Pitch,n.Channel))
                    throw new InvalidOperationException("Unmatched MIDI release");
            }
            int size=Math.Min(frames-done,mono.Length);
            if(next<commands.Length) size=(int)Math.Min(size,commands[next].Frame-synth.Position);
            synth.Render(mono,0,size);
            for(int i=0;i<size;i++) {
                int k=(done+i)*2;
                if(ramp>0) { level+=(target-level)/ramp; ramp--; }
                float value=mono[i]*level;
                stereo[k]+=value; stereo[k+1]+=value;
            }
            done+=size;
        }
    }
}
