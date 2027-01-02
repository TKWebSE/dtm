using System;
using System.IO;
using System.Collections.Immutable;
using System.Threading;
using NAudio.Wave;

// A single reader owns cursor and submitted. The UI only publishes immutable
// snapshots and seek requests. Imported PCM arrays are never edited in place.
sealed class Blocks : ISampleProvider {
    readonly record struct Lane(float L,float R);
    readonly RenderSnapshot arrangement;
    sealed record MixerState(ImmutableArray<Lane> Lanes,bool SuppressMidi);
    MixerState mixer;
    readonly int trackCount;
    readonly int length;
    int cursor;
    readonly MidiRenderer midi;
    internal int ActiveVoices => midi?.Active ?? 0;
    internal void StopVoices() => midi?.Stop();
    // Single UI producer packs generation and target into one atomic word.
    // The render thread returns clock anchors through a bounded SPSC queue.
    readonly record struct Anchor(long Request,long Submitted);
    readonly Anchor[] anchors=new Anchor[128];
    int head,tail;
    long request,applied,submitted;
    Anchor audible;
    public bool Pending => audible.Request!=Volatile.Read(ref request);

    const int Ramp=480; // 10 ms
    const int Blend=240;
    struct Level {
        public float Left,Right,L,R;
        public int Remaining;
    }
    readonly Level[] levels;
    int blendLeft;
    float lastL,lastR,fromL,fromR;

    public WaveFormat WaveFormat { get; }=WaveFormat.CreateIeeeFloatWaveFormat(48000,2);
    public Blocks(Mix mix,int start) {
        arrangement=mix.Plan ?? new ProjectModel(mix).Compile();
        length=ProjectModel.PlaybackFrames(arrangement.Frames);
        if(start<0 || start>=length) throw new InvalidDataException("出力する音声がありません。");
        if(!arrangement.Events.IsEmpty) midi=new MidiRenderer(arrangement,start);
        cursor=start;
        request=applied=start;
        audible=new Anchor(start,0);
        trackCount=mix.Count;
        Publish(mix);
        midi?.InitializeLevel(mixer.SuppressMidi);
        var lanes=mixer.Lanes;
        levels=new Level[lanes.Length];
        for(int i=0;i<lanes.Length;i++)
            levels[i]=new Level{Left=lanes[i].L,L=lanes[i].L,Right=lanes[i].R,R=lanes[i].R};
    }
    public void Publish(Mix mix) {
        if(mix.Count!=trackCount) throw new InvalidOperationException("Track count changed");
        bool solo=arrangement.MidiSolo;
        foreach(var track in mix) {
            if(track.Gain is <0 or >200 || track.Pan is <-100 or >100)
                throw new InvalidDataException("Invalid mixer level");
            solo|=track.Solo;
        }
        var snapshot=ImmutableArray.CreateBuilder<Lane>(arrangement.Regions.Length);
        foreach(var region in arrangement.Regions) {
            var t=mix[region.Track];
            float scale=t.Mute || (solo && !t.Solo) ? 0 : t.Gain/(10000f*32768);
            snapshot.Add(new Lane(
                scale*Math.Min(100,100-t.Pan),scale*Math.Min(100,100+t.Pan)));
        }
        Volatile.Write(ref mixer,new MixerState(snapshot.MoveToImmutable(),solo && !arrangement.MidiSolo));
    }
    public void Seek(int frame) {
        long generation=unchecked((Volatile.Read(ref request)>>32)+1);
        Volatile.Write(ref request,(generation<<32)|(uint)Math.Clamp(frame,0,length));
    }

    // UI thread only. Keep reporting the old timeline until the output clock
    // has consumed audio preceding the next seek, including queued silence.
    public int Position(long deviceFrames) {
        while(head!=Volatile.Read(ref tail)) {
            var next=anchors[head];
            if(deviceFrames<next.Submitted) break;
            audible=next;
            Volatile.Write(ref head,(head+1)%anchors.Length);
        }
        return (int)Math.Clamp((long)(uint)audible.Request+deviceFrames-audible.Submitted,0,length);
    }

    public int Read(Span<float> buffer) {
        if((buffer.Length&1)!=0) throw new ArgumentException("Expected complete stereo frames.",nameof(buffer));
        if(buffer.IsEmpty) return 0;
        long latest=Volatile.Read(ref request);
        int next=(tail+1)%anchors.Length;
        // If the UI stalls, keep rendering. Never overwrite an unread anchor.
        if(latest!=applied && next!=Volatile.Read(ref head)) {
            cursor=(int)latest;
            midi?.Seek(cursor);
            applied=latest;
            fromL=lastL;
            fromR=lastR;
            blendLeft=Blend;
            anchors[tail]=new Anchor(latest,submitted);
            Volatile.Write(ref tail,next);
        }
        buffer.Clear();
        int frames=Math.Min(buffer.Length/2,length-cursor);
        var state=Volatile.Read(ref mixer);
        var snapshot=state.Lanes;
        for(int j=0;j<snapshot.Length;j++) {
            var lane=snapshot[j];
            ref var level=ref levels[j];
            if(level.L!=lane.L || level.R!=lane.R) {
                level.L=lane.L;
                level.R=lane.R;
                level.Remaining=Ramp;
            }
            var region=arrangement.Regions[j];
            var clip=region.Clip;
            if(level.Remaining==0 && (clip.End<=cursor || clip.Start>=cursor+frames)) continue;
            for(int i=0;i<frames;i++) {
                if(level.Remaining>0) {
                    level.Left+=(level.L-level.Left)/level.Remaining;
                    level.Right+=(level.R-level.Right)/level.Remaining;
                    level.Remaining--;
                }
                long frame=(long)cursor+i;
                if(frame<clip.Start || frame>=clip.End) continue;
                long index=clip.Offset+(frame-clip.Start);
                float gain=(float)clip.GainAt(frame);
                buffer[2*i]+=level.Left*gain*region.Source.Sample(index,0);
                buffer[2*i+1]+=level.Right*gain*region.Source.Sample(index,1);
            }
        }
        midi?.Add(buffer,frames,state.SuppressMidi);
        for(int i=0;i<buffer.Length/2;i++) {
            lastL=Math.Clamp(buffer[2*i],-1f,32767f/32768);
            lastR=Math.Clamp(buffer[2*i+1],-1f,32767f/32768);
            if(blendLeft>0) {
                float weight=--blendLeft/(float)Blend;
                lastL+=(fromL-lastL)*weight;
                lastR+=(fromR-lastR)*weight;
            }
            buffer[2*i]=lastL;
            buffer[2*i+1]=lastR;
        }
        cursor+=frames;
        submitted+=buffer.Length/2;
        return buffer.Length;
    }

    // Offline caller only. Quantization and I/O never run on the device thread.
    public void WritePcm(BinaryWriter writer,int frames) {
        Span<float> samples=stackalloc float[512];
        while(frames>0) {
            int count=Math.Min(256,frames);
            var block=samples[..(count*2)];
            Read(block);
            foreach(float sample in block) writer.Write((short)MathF.Round(sample*32768));
            frames-=count;
        }
    }
}
