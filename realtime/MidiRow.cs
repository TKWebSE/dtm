using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

sealed partial class Studio {
    internal sealed class MidiRow : Control {
        readonly Studio ui;
        internal readonly int Id;
        internal readonly Fader Volume=new(){Minimum=0,Maximum=200,Default=100,Caption="音量",Width=264};
        internal readonly Toggle Muted=new(){Text="M",OnColor=Theme.Mute,AccessibleName="MIDI 消音"};
        internal readonly Toggle Solo=new(){Text="S",OnColor=Theme.Solo,AccessibleName="MIDI ソロ"};
        readonly GlassButton remove=new(){IconOnly=true,Icon=Glyph.Close,Width=28,Height=24,Text="削除"};
        internal readonly TextBox Title=new(){BorderStyle=BorderStyle.FixedSingle,Width=154,
            BackColor=Theme.Raised,ForeColor=Theme.Text,Font=Theme.Ui,MaxLength=256};
        readonly int channel;
        readonly MidiClipRow[] items;
        readonly ILookup<int,MidiNoteRow> notes;
        MidiClipRow drag,preview;
        int anchor;
        bool resize;
        public MidiRow(Studio owner,MidiTrackRow t) {
            ui=owner; Id=t.Id; channel=t.Channel;
            items=ui.model.Midi.Clips.Where(c=>c.TrackId==Id).ToArray();
            var ids=items.Select(c=>c.Id).ToHashSet();
            notes=ui.model.Midi.Rows.Where(n=>ids.Contains(n.ClipId)).ToLookup(n=>n.ClipId);
            SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|
                ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|ControlStyles.Selectable,true);
            BackColor=Theme.Card; Height=Lanes.RowHeight; Margin=new Padding(0,0,0,Theme.Gap);
            TabStop=true; AccessibleName=t.Name+" MIDI";
            Title.Text=t.Name; Title.AccessibleName="MIDIトラック名";
            Title.Location=new Point(14,10); Muted.Location=new Point(182,10);
            Solo.Location=new Point(214,10); remove.Location=new Point(254,10);
            Volume.Location=new Point(14,42); Volume.Format=v=>v+"%";
            Volume.Value=t.Gain; Volume.Snap();
            Muted.Checked=t.Mute; Solo.Checked=t.Solo;
            Controls.AddRange([Title,Muted,Solo,remove,Volume]);
            foreach(Control c in Controls) c.GotFocus+=(_,_)=>Pick();
            remove.Click+=(_,_)=>ui.Safe(()=>{ Pick(); ui.DeleteMidi(true); });
            Muted.CheckedChanged+=(_,_)=>ui.UpdateMidiTrack(Id,r=>r with {Mute=Muted.Checked});
            Solo.CheckedChanged+=(_,_)=>ui.UpdateMidiTrack(Id,r=>r with {Solo=Solo.Checked});
            ui.WatchGain(Volume,v=>ui.UpdateMidiTrack(Id,r=>r with {Gain=v}));
            Title.Leave+=(_,_)=>Rename();
            Title.KeyDown+=(_,e)=>{
                if(e.KeyCode is Keys.Enter or Keys.Escape) {
                    e.SuppressKeyPress=true;
                    if(e.KeyCode==Keys.Escape) Title.Text=CurrentName();
                    Focus();
                }
            };
        }
        string CurrentName()=>ui.model.Midi.Tracks.FirstOrDefault(t=>t.Id==Id).Name;
        void Rename() {
            if(IsDisposed || Disposing || ui.Disposing || CurrentName()==null) return;
            if(ui.Locked) { Title.Text=CurrentName(); return; }
            try { ui.UpdateMidiTrack(Id,t=>t with {Name=Title.Text}); }
            catch(System.IO.InvalidDataException) {
                Title.Text=CurrentName();
                ui.status.Text="  名前を変更できません。空白のみ、ファイル名に使えない文字、長すぎる名前は無効です。";
            }
        }
        void Pick() {
            if(ui.selectedTrack!=Id) ui.SelectMidi(Id,items.FirstOrDefault().Id);
        }
        public void Sync(bool edit) {
            Title.ReadOnly=!edit;
            Volume.Enabled=Muted.Enabled=Solo.Enabled=remove.Enabled=edit;
            if(!edit) CancelDrag();
            Invalidate();
        }
        int WidthOfLane=>Math.Max(1,Width-Lanes.Header-Theme.Gap);
        int X(long frame)=>Lanes.Header+(int)(WidthOfLane*(Math.Min(frame,ui.seek.Maximum)/(double)ui.seek.Maximum));
        long Frame(int x)=>(long)Math.Round(Math.Max(0,x-Lanes.Header)*(double)ui.seek.Maximum/WidthOfLane);
        Rectangle BoundsOf(MidiClipRow c) {
            int left=X(ui.FrameAt(c.Start)),right=X(ui.FrameAt(c.Start+c.Length));
            return new Rectangle(left,7,Math.Max(4,right-left),Height-14);
        }
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            g.Clear(Theme.Card);
            using var lane=new SolidBrush(Theme.Lane);
            g.FillRectangle(lane,Lanes.Header,0,WidthOfLane,Height);
            Theme.Label(g,$"Ch {channel+1} · 共有内蔵音源"+(channel==9?" · 打楽器の区別なし":""),
                Theme.Small,new Rectangle(14,68,Lanes.Header-20,21),Theme.TextDim,TextFormatFlags.Left);
            using var accent=new Pen(Theme.Accent,2);
            using var edge=new Pen(Theme.Stroke);
            using var noteBrush=new SolidBrush(Theme.Wave);
            using var fill=new SolidBrush(Color.FromArgb(24,64,65));
            if(ui.selectedTrack==Id) g.DrawLine(accent,2,0,2,Height);
            foreach(var clip in items) {
                var c=drag.Id==clip.Id?preview:clip;
                var box=BoundsOf(c);
                g.FillRectangle(fill,box);
                g.DrawRectangle(ui.selectedClip==c.Id?accent:edge,box);
                if(box.Width>40) Theme.Label(g,$"MIDI {c.Id}  ·  {c.Length} tick",Theme.Small,
                    new Rectangle(box.X+5,10,box.Width-10,18),Theme.Text,TextFormatFlags.Left);
                foreach(var n in notes[c.Id]) {
                    long tick=(long)c.Start+n.Offset;
                    int x=X(ui.FrameAt(tick)),right=X(ui.FrameAt(tick+n.Length));
                    g.FillRectangle(noteBrush,x,30+(127-n.Pitch)*50/127,Math.Max(2,right-x),3);
                }
                g.DrawLine(edge,box.Right-5,34,box.Right-5,66);
            }
            int pos=X(ui.seek.Value);
            g.DrawLine(Pens.White,pos,0,pos,Height);
        }
        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if(e.Button!=MouseButtons.Left) return;
            Focus();
            if(e.X<Lanes.Header) { Pick(); return; }
            // Repeated clicks also reach clips fully covered by another clip.
            var hits=items.Where(item=>BoundsOf(item).Contains(e.Location)).ToArray();
            int previous=Array.FindIndex(hits,item=>item.Id==ui.selectedClip);
            var c=hits.Length==0 ? default : hits[previous<=0 ? hits.Length-1 : previous-1];
            ui.SelectMidi(Id,c.Id);
            ui.Safe(()=>ui.Jump((int)Math.Min(Frame(e.X),ui.Locked?ui.mix.Frames:ui.seek.Maximum)));
            if(c.Id==0 || ui.Locked) return;
            drag=preview=c; anchor=e.X; resize=e.X>=BoundsOf(c).Right-9; Capture=true;
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            if(drag.Id==0) {
                Cursor=items.Any(c=>BoundsOf(c).Contains(e.Location) && e.X>=BoundsOf(c).Right-9)
                    ? Cursors.SizeWE : Cursors.Default;
                return;
            }
            int delta=ui.SnapTick(Frame(e.X))-ui.SnapTick(Frame(anchor));
            preview=resize?drag with {Length=Math.Max(1,drag.Length+delta)}:
                drag with {Start=(int)Math.Clamp((long)drag.Start+delta,0,int.MaxValue)};
            Invalidate();
        }
        public bool CancelDrag() {
            if(drag.Id==0) return false;
            drag=default; Capture=false; Invalidate(); return true;
        }
        protected override void OnMouseCaptureChanged(EventArgs e) {
            base.OnMouseCaptureChanged(e);
            if(!Capture) CancelDrag();
        }
        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);
            if(e.Button==MouseButtons.Left && drag.Id!=0) {
                var c=preview; CancelDrag();
                ui.Safe(()=>ui.PlaceMidi(c.Id,c.Start,c.Length));
            }
        }
    }
}
