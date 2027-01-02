using System;

namespace Dtm.SynthDomain {
    public enum Waveform { Sine, Triangle }

    // Single-owner, block-driven mono synth. Note commands act at Position before next Render.
    // All methods must be called serially by the same owner; not thread-safe.
    public sealed class BasicSynth {
        public const int MaxBlockFrames=16384;
        sealed class Voice {
            public bool Active, Releasing;
            public int Pitch, Channel, Age, RemainingRelease;
            public double Phase, PhaseStep, Level, ReleaseLevel, Velocity;
        }
        readonly Voice[] voices;
        readonly int attackFrames, releaseFrames;
        readonly double masterGain;
        readonly Waveform wave;
        public readonly int SampleRate, Polyphony;
        public long Position { get; private set; }
        public int ActiveVoiceCount {
            get { int n=0; foreach(var voice in voices) if(voice.Active)n++; return n; }
        }

        public BasicSynth(int sampleRate=48000,int polyphony=16,Waveform waveform=Waveform.Sine,
                          int attackMilliseconds=5,int releaseMilliseconds=10,double gain=0.25) {
            if(sampleRate<8000 || sampleRate>192000) throw new ArgumentOutOfRangeException("sampleRate");
            if(polyphony<1 || polyphony>64) throw new ArgumentOutOfRangeException("polyphony");
            if(waveform!=Waveform.Sine && waveform!=Waveform.Triangle) throw new ArgumentOutOfRangeException("waveform");
            if(attackMilliseconds<1 || attackMilliseconds>1000) throw new ArgumentOutOfRangeException("attackMilliseconds");
            if(releaseMilliseconds<1 || releaseMilliseconds>1000) throw new ArgumentOutOfRangeException("releaseMilliseconds");
            if(double.IsNaN(gain) || gain<0 || gain>1) throw new ArgumentOutOfRangeException("gain");
            SampleRate=sampleRate; Polyphony=polyphony; wave=waveform; masterGain=gain;
            attackFrames=(int)Math.Round(sampleRate*(double)attackMilliseconds/1000,MidpointRounding.AwayFromZero);
            releaseFrames=(int)Math.Round(sampleRate*(double)releaseMilliseconds/1000,MidpointRounding.AwayFromZero);
            voices=new Voice[polyphony];
            for(int i=0;i<polyphony;i++) voices[i]=new Voice();
        }
        static void CheckChannel(int channel) {
            if(channel<0 || channel>15) throw new ArgumentOutOfRangeException("channel");
        }
        static void CheckPitch(int pitch) {
            if(pitch<0 || pitch>127) throw new ArgumentOutOfRangeException("pitch");
        }
        public static double Frequency(int pitch) {
            CheckPitch(pitch); return 440*Math.Pow(2,(pitch-69)/12.0);
        }

        // Returns false without mutation when already held or all voices (including released tails) are occupied.
        // Velocity zero is deliberately invalid here. MIDI callers translate note-on velocity zero to NoteOff.
        public bool NoteOn(int pitch,int velocity,int channel=0) {
            return NoteOn(pitch,velocity,channel,1.0);
        }

        public bool NoteOn(int pitch,int velocity,int channel,double gain) {
            if(!(gain>=0 && gain<=2)) throw new ArgumentOutOfRangeException("gain");
            CheckPitch(pitch); CheckChannel(channel);
            if(velocity<1 || velocity>127) throw new ArgumentOutOfRangeException("velocity");
            double freq=Frequency(pitch);
            if(freq>=SampleRate/2.0) throw new ArgumentOutOfRangeException("pitch","Fundamental exceeds Nyquist.");
            Voice free=null;
            foreach(var v in voices) {
                if(v.Active && !v.Releasing && v.Pitch==pitch && v.Channel==channel) return false;
                if(!v.Active && free==null) free=v;
            }
            if(free==null) return false;
            free.Active=true; free.Releasing=false; free.Pitch=pitch; free.Channel=channel;
            free.Age=0; free.RemainingRelease=0; free.Phase=0; free.PhaseStep=freq/SampleRate;
            free.Level=0; free.ReleaseLevel=0; free.Velocity=velocity/127.0*gain;
            return true;
        }
        public bool NoteOff(int pitch,int channel=0) {
            CheckPitch(pitch); CheckChannel(channel);
            foreach(var v in voices) {
                if(v.Active && !v.Releasing && v.Pitch==pitch && v.Channel==channel) {
                    BeginRelease(v); return true;
                }
            }
            return false;
        }
        void BeginRelease(Voice voice) {
            if(voice.Level<=0) { voice.Active=false; voice.Releasing=false; return; }
            voice.Releasing=true; voice.RemainingRelease=releaseFrames; voice.ReleaseLevel=voice.Level;
        }
        // Soft stop; release all held voices, including all channels. Existing release tails continue.
        public void AllNotesOff() {
            foreach(var v in voices) if(v.Active && !v.Releasing)BeginRelease(v);
        }
        public void AllNotesOff(int channel) {
            CheckChannel(channel);
            foreach(var v in voices) if(v.Active && !v.Releasing && v.Channel==channel)BeginRelease(v);
        }
        // Hard reset for seek or engine reinitialization. Does not reconstruct historic notes.
        public void Reset(long position=0) {
            if(position<0)throw new ArgumentOutOfRangeException("position");
            foreach(var v in voices) { v.Active=false; v.Releasing=false; }
            Position=position;
        }
        double Sample(double phase) {
            if(wave==Waveform.Sine)return Math.Sin(phase*2*Math.PI);
            // Basic unbandlimited triangle; the caller can choose sine for cleaner high notes.
            return 1-4*Math.Abs((((phase+0.25)%1.0))-0.5);
        }
        // Overwrites the requested mono segment only; does not allocate and does not use external I/O.
        // To place commands mid-block, split the block at event positions.
        // Validation happens before changing the buffer or state.
        public void Render(float[] output,int offset,int frameCount) {
            if(output==null)throw new ArgumentNullException("output");
            if(offset<0 || offset>output.Length)throw new ArgumentOutOfRangeException("offset");
            if(frameCount<0 || frameCount>MaxBlockFrames || frameCount>output.Length-offset ||
                frameCount>long.MaxValue-Position) throw new ArgumentOutOfRangeException("frameCount");
            Array.Clear(output,offset,frameCount);
            foreach(var v in voices) {
                if(!v.Active)continue;
                for(int i=0;i<frameCount;i++) {
                    if(v.Releasing) v.Level=v.ReleaseLevel*v.RemainingRelease/releaseFrames;
                    else v.Level=Math.Min(1.0,v.Age/(double)attackFrames);
                    output[offset+i]+=(float)(Sample(v.Phase)*v.Level*v.Velocity*masterGain);
                    v.Phase+=v.PhaseStep;
                    if(v.Phase>=1)v.Phase-=1;
                    if(v.Releasing) {
                        if(--v.RemainingRelease<=0){v.Active=false;v.Releasing=false;v.Level=0;break;}
                        v.Level=v.ReleaseLevel*v.RemainingRelease/releaseFrames;
                    } else if(v.Age<attackFrames) {
                        ++v.Age;v.Level=Math.Min(1.0,v.Age/(double)attackFrames);
                    }
                }
            }
            for(int i=offset;i<offset+frameCount;i++) {
                if(output[i]>1)output[i]=1;
                else if(output[i]<-1)output[i]=-1;
            }
            Position+=frameCount;
        }
    }
}
