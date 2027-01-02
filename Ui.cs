using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Sonaris UI toolkit: owner-drawn dark glass controls on plain WinForms.
// Kept to C# 5 because the .NET Framework build (build.ps1) compiles this file too.
// Design rules and tokens live in DESIGN.md. No web runtime and nothing here touches the audio thread.

static class Theme {
    internal const string AppName="Sonaris";
    public static readonly Color Base=Color.FromArgb(11,14,20);
    public static readonly Color BaseTop=Color.FromArgb(19,24,34);
    public static readonly Color Card=Color.FromArgb(20,25,34);
    public static readonly Color Lane=Color.FromArgb(16,20,28);
    public static readonly Color Raised=Color.FromArgb(34,41,55);
    public static readonly Color Hover=Color.FromArgb(45,54,72);
    public static readonly Color Pressed=Color.FromArgb(27,33,45);
    public static readonly Color Stroke=Color.FromArgb(41,49,64);
    public static readonly Color Edge=Color.FromArgb(34,255,255,255);
    public static readonly Color Text=Color.FromArgb(232,236,242);
    public static readonly Color TextDim=Color.FromArgb(150,161,179);
    public static readonly Color TextOff=Color.FromArgb(92,102,120);
    public static readonly Color Accent=Color.FromArgb(76,194,255);
    public static readonly Color AccentText=Color.FromArgb(6,22,34);
    public static readonly Color Wave=Color.FromArgb(64,214,190);
    public static readonly Color WaveDim=Color.FromArgb(150,64,214,190);
    public static readonly Color Mute=Color.FromArgb(242,184,75);
    public static readonly Color Solo=Color.FromArgb(146,214,112);
    public static readonly Color Danger=Color.FromArgb(255,118,118);
    public static readonly Color Meter=Color.FromArgb(108,222,140);
    public static readonly Color MeterHot=Color.FromArgb(255,196,92);
    public const int Radius=6, Gap=8;

    static Font ui, bold, small, mono, monoSmall;
    static Font Make(string family,float size,FontStyle style) {
        try { return new Font(family,size,style); } catch(ArgumentException) { return new Font(FontFamily.GenericSansSerif,size,style); }
    }
    static string MonoFamily() {
        foreach(var f in FontFamily.Families)
            if(f.Name=="Cascadia Mono") return f.Name;
        return "Consolas";
    }
    public static Font Ui { get { return ui ?? (ui=Make("Yu Gothic UI",9.5f,FontStyle.Regular)); } }
    public static Font Bold { get { return bold ?? (bold=Make("Yu Gothic UI",9.5f,FontStyle.Bold)); } }
    public static Font Small { get { return small ?? (small=Make("Yu Gothic UI",8.25f,FontStyle.Regular)); } }
    public static Font Mono { get { return mono ?? (mono=Make(MonoFamily(),15.5f,FontStyle.Regular)); } }
    public static Font MonoSmall { get { return monoSmall ?? (monoSmall=Make(MonoFamily(),8.5f,FontStyle.Regular)); } }

    public static GraphicsPath Round(RectangleF r,float radius) {
        var p=new GraphicsPath();
        float d=Math.Max(0.1f,Math.Min(radius*2,Math.Min(r.Width,r.Height)));
        p.AddArc(r.X,r.Y,d,d,180,90);
        p.AddArc(r.Right-d,r.Y,d,d,270,90);
        p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);
        p.AddArc(r.X,r.Bottom-d,d,d,90,90);
        p.CloseFigure();
        return p;
    }
    // A glass card: dark fill, hairline stroke and a soft highlight on the upper edge.
    public static void Glass(Graphics g,Rectangle r,Color fill,int radius) {
        if(r.Width<2 || r.Height<2) return;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        var box=new RectangleF(r.X+0.5f,r.Y+0.5f,r.Width-1,r.Height-1);
        using(var path=Round(box,radius)) {
            using(var brush=new LinearGradientBrush(r,Lighten(fill,0.045f),fill,LinearGradientMode.Vertical)) g.FillPath(brush,path);
            using(var pen=new Pen(Stroke)) g.DrawPath(pen,path);
        }
        using(var pen=new Pen(Edge))
            g.DrawLine(pen,box.X+radius,box.Y+0.5f,box.Right-radius,box.Y+0.5f);
    }
    public static Color Lighten(Color c,float amount) {
        return Color.FromArgb(c.A,(int)(c.R+(255-c.R)*amount),(int)(c.G+(255-c.G)*amount),(int)(c.B+(255-c.B)*amount));
    }
    public static Color Mix(Color a,Color b,float t) {
        t=Math.Max(0,Math.Min(1,t));
        return Color.FromArgb((int)(a.A+(b.A-a.A)*t),(int)(a.R+(b.R-a.R)*t),(int)(a.G+(b.G-a.G)*t),(int)(a.B+(b.B-a.B)*t));
    }
    public static void FocusRing(Graphics g,Rectangle r,int radius) {
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var path=Round(new RectangleF(r.X+1,r.Y+1,r.Width-3,r.Height-3),radius))
        using(var pen=new Pen(Accent,2f)) g.DrawPath(pen,path);
    }
    public static void Label(Graphics g,string text,Font font,Rectangle r,Color color,TextFormatFlags flags) {
        TextRenderer.DrawText(g,text,font,r,color,flags|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis);
    }
    public static string Clock(long frames) {
        if(frames<0) frames=0;
        long ms=frames*1000/48000;
        return String.Format("{0:00}:{1:00}.{2:000}",ms/60000,ms/1000%60,ms%1000);
    }
    public static void Smooth(Control c) {
        typeof(Control).GetMethod("SetStyle",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)
            .Invoke(c,new object[]{ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint,true});
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
    // Dark title bar on Windows 10 20H1+ and 11. Purely cosmetic, so any failure is ignored.
    public static void DarkTitle(IntPtr handle) {
        try { int on=1; DwmSetWindowAttribute(handle,20,ref on,4); } catch(Exception) { }
    }
}

interface IAnimated { bool Step(); }

// One shared 60 Hz UI timer. Animations snap to their target when Windows animations are off.
static class Motion {
    static readonly List<IAnimated> items=new List<IAnimated>();
    static Timer timer;
    static bool? reduced;
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(int action,int param,ref bool value,int ini);
    public static bool Reduced {
        get {
            if(reduced==null) {
                bool on=true;
                try { SystemParametersInfo(0x1042,0,ref on,0); } catch(Exception) { on=true; }
                reduced=!on;
            }
            return reduced.Value;
        }
        set { reduced=value; }
    }
    public static void Start(IAnimated item) {
        if(Reduced) { while(item.Step()) { } return; }
        if(!items.Contains(item)) items.Add(item);
        if(timer==null) { timer=new Timer{Interval=15}; timer.Tick+=Tick; }
        timer.Enabled=true;
    }
    public static bool Active { get { return items.Count>0; } }
    static void Tick(object sender,EventArgs e) {
        for(int i=items.Count-1;i>=0;i--) {
            bool keep;
            try { keep=items[i].Step(); } catch(Exception) { keep=false; }
            if(!keep) items.RemoveAt(i);
        }
        if(items.Count==0) timer.Enabled=false;
    }
    // Critically damped approach: fast start, soft landing.
    public static float Toward(float current,float target,float rate) {
        if(Reduced) return target;
        float next=current+(target-current)*rate;
        return Math.Abs(target-next)<0.004f ? target : next;
    }
}

enum Glyph { None, Play, Stop, ToStart, Panel, Plus, Close }

sealed class GlassButton : Button, IAnimated {
    float hot, hotTarget;
    bool down;
    public Glyph Icon;
    public bool Primary, Round, IconOnly;
    public GlassButton() {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|ControlStyles.SupportsTransparentBackColor,true);
        FlatStyle=FlatStyle.Flat;
        FlatAppearance.BorderSize=0;
        Font=Theme.Ui;
        ForeColor=Theme.Text;
        BackColor=Color.Transparent;
        Height=32;
        Margin=new Padding(0,0,6,0);
        Cursor=Cursors.Hand;
    }
    public void Fit() {
        if(IconOnly) return;
        int w=TextRenderer.MeasureText(Text,Font).Width+(Icon==Glyph.None?22:42);
        Width=Math.Max(Height+8,w);
    }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); if(AccessibleName==null || IconOnly) AccessibleName=Text; Invalidate(); }
    public bool Step() {
        if(IsDisposed) return false;
        hot=Motion.Toward(hot,hotTarget,0.28f);
        Invalidate();
        return hot!=hotTarget;
    }
    void Hot(float target) { hotTarget=target; Motion.Start(this); }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Hot(1); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); down=false; Hot(0); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); down=true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); down=false; Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        var r=new Rectangle(0,0,Width,Height);
        Color fill=Primary ? Theme.Mix(Theme.Accent,Color.White,hot*0.18f) : Theme.Mix(Theme.Raised,Theme.Hover,hot);
        if(down && Enabled) fill=Primary ? Theme.Mix(Theme.Accent,Color.Black,0.18f) : Theme.Pressed;
        if(!Enabled) fill=Theme.Mix(Theme.Raised,Theme.Card,0.6f);
        float radius=Round ? Height/2f : Theme.Radius;
        var box=new RectangleF(0.5f,0.5f,Width-1,Height-1);
        if(down && Enabled) box.Inflate(-0.5f,-0.5f);
        using(var path=Theme.Round(box,radius)) {
            using(var brush=new LinearGradientBrush(r,Theme.Lighten(fill,0.07f),fill,LinearGradientMode.Vertical)) g.FillPath(brush,path);
            using(var pen=new Pen(Primary ? Theme.Mix(Theme.Accent,Color.White,0.35f) : Theme.Mix(Theme.Stroke,Theme.TextOff,hot*0.6f))) g.DrawPath(pen,path);
        }
        if(!down) using(var pen=new Pen(Theme.Edge)) g.DrawLine(pen,box.X+radius,1.5f,box.Right-radius,1.5f);
        Color ink=!Enabled ? Theme.TextOff : Primary ? Theme.AccentText : Theme.Text;
        int text=0;
        if(Icon!=Glyph.None) {
            int size=IconOnly ? Math.Min(Width,Height)*2/5 : 12;
            var at=IconOnly ? new Rectangle((Width-size)/2,(Height-size)/2,size,size) : new Rectangle(14,(Height-12)/2,12,12);
            Draw(g,Icon,at,ink);
            text=IconOnly ? 0 : 20;
        }
        if(!IconOnly)
            Theme.Label(g,Text,Font,new Rectangle(text,0,Width-text,Height),ink,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        if(Focused && ShowFocusCues) Theme.FocusRing(g,r,(int)radius);
    }
    internal static void Draw(Graphics g,Glyph icon,Rectangle r,Color ink) {
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var brush=new SolidBrush(ink))
        using(var pen=new Pen(ink,1.6f)) {
            switch(icon) {
                case Glyph.Play:
                    g.FillPolygon(brush,new[]{new PointF(r.X+r.Width*0.18f,r.Y),new PointF(r.Right,r.Y+r.Height/2f),new PointF(r.X+r.Width*0.18f,r.Bottom)});
                    break;
                case Glyph.Stop:
                    using(var p=Theme.Round(new RectangleF(r.X+1,r.Y+1,r.Width-2,r.Height-2),2)) g.FillPath(brush,p);
                    break;
                case Glyph.ToStart:
                    g.FillRectangle(brush,r.X,r.Y,2.2f,r.Height);
                    g.FillPolygon(brush,new[]{new PointF(r.Right,r.Y),new PointF(r.X+3,r.Y+r.Height/2f),new PointF(r.Right,r.Bottom)});
                    break;
                case Glyph.Panel:
                    g.DrawRectangle(pen,r.X,r.Y+1,r.Width,r.Height-2);
                    g.FillRectangle(brush,r.Right-r.Width/3f,r.Y+1,r.Width/3f,r.Height-2);
                    break;
                case Glyph.Plus:
                    g.DrawLine(pen,r.X+r.Width/2f,r.Y,r.X+r.Width/2f,r.Bottom);
                    g.DrawLine(pen,r.X,r.Y+r.Height/2f,r.Right,r.Y+r.Height/2f);
                    break;
                case Glyph.Close:
                    g.DrawLine(pen,r.X+1,r.Y+1,r.Right-1,r.Bottom-1);
                    g.DrawLine(pen,r.Right-1,r.Y+1,r.X+1,r.Bottom-1);
                    break;
            }
        }
    }
}

// Mute / solo pill. Still a CheckBox, so Space toggles it and keyboard users get the native behaviour.
sealed class Toggle : CheckBox, IAnimated {
    float on, hot, hotTarget;
    public Color OnColor=Theme.Accent;
    public Toggle() {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|ControlStyles.SupportsTransparentBackColor,true);
        BackColor=Color.Transparent;
        Appearance=Appearance.Button;
        Size=new Size(28,24);
        Font=Theme.Bold;
        Cursor=Cursors.Hand;
        Margin=new Padding(0,0,4,0);
    }
    public bool Step() {
        if(IsDisposed) return false;
        on=Motion.Toward(on,Checked?1:0,0.3f);
        hot=Motion.Toward(hot,hotTarget,0.3f);
        Invalidate();
        return on!=(Checked?1:0) || hot!=hotTarget;
    }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Motion.Start(this); }
    protected override void OnCreateControl() { base.OnCreateControl(); on=Checked?1:0; }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hotTarget=1; Motion.Start(this); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hotTarget=0; Motion.Start(this); }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        var box=new RectangleF(0.5f,0.5f,Width-1,Height-1);
        Color fill=Theme.Mix(Theme.Mix(Theme.Raised,Theme.Hover,hot),OnColor,on);
        using(var path=Theme.Round(box,5)) {
            using(var brush=new SolidBrush(fill)) g.FillPath(brush,path);
            using(var pen=new Pen(Theme.Mix(Theme.Stroke,Theme.Lighten(OnColor,0.3f),on))) g.DrawPath(pen,path);
        }
        Theme.Label(g,Text,Font,new Rectangle(0,0,Width,Height),Theme.Mix(Theme.TextDim,Theme.AccentText,on),
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        if(Focused && ShowFocusCues) Theme.FocusRing(g,new Rectangle(0,0,Width,Height),5);
    }
}

// Horizontal fader for gain and pan. Drag, arrow keys (Shift = 10 steps), Home/End, double-click to reset.
sealed class Fader : Control, IAnimated {
    int min, max=100, value, origin;
    float shown;
    bool dragging, hot;
    public int Default;
    public string Caption="";
    public Func<int,string> Format;
    public event EventHandler ValueChanged;
    public Fader() {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|ControlStyles.Selectable|ControlStyles.SupportsTransparentBackColor,true);
        BackColor=Color.Transparent;
        TabStop=true;
        Size=new Size(150,22);
        Cursor=Cursors.Hand;
        Margin=new Padding(0,0,6,0);
        AccessibleRole=AccessibleRole.Slider;
    }
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Minimum { get { return min; } set { min=value; Value=Math.Max(this.value,value); } }
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Maximum { get { return max; } set { max=value; Value=Math.Min(this.value,value); } }
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Origin { get { return origin; } set { origin=value; Invalidate(); } }
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value {
        get { return value; }
        set {
            int next=Math.Max(min,Math.Min(max,value));
            if(next==this.value) return;
            this.value=next;
            AccessibleDescription=Text;
            Motion.Start(this);
            if(ValueChanged!=null) ValueChanged(this,EventArgs.Empty);
        }
    }
    public override string Text { get { return Format!=null ? Format(value) : value.ToString(); } set { } }
    public void Snap() { shown=value; Invalidate(); }
    public bool Step() {
        if(IsDisposed) return false;
        shown=dragging ? value : Motion.Toward(shown,value,0.35f);
        if(Math.Abs(shown-value)<0.05f) shown=value;
        Invalidate();
        return shown!=value;
    }
    Rectangle Track { get { int label=Caption.Length>0?34:0; return new Rectangle(label+6,0,Math.Max(10,Width-label-6-48),Height); } }
    void FromX(int x) {
        var t=Track;
        double f=(x-t.X)/(double)Math.Max(1,t.Width);
        Value=(int)Math.Round(min+Math.Max(0,Math.Min(1,f))*(max-min));
    }
    protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);
        Focus();
        if(e.Button!=MouseButtons.Left) return;
        dragging=true; FromX(e.X); shown=value; Invalidate();
    }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if(dragging) { FromX(e.X); shown=value; Invalidate(); } }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragging=false; }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hot=true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hot=false; Invalidate(); }
    protected override void OnDoubleClick(EventArgs e) { base.OnDoubleClick(e); Value=Default; }
    protected override void OnMouseWheel(MouseEventArgs e) {
        base.OnMouseWheel(e);
        if(Focused) Value+=Math.Sign(e.Delta)*((ModifierKeys&Keys.Shift)!=0?10:1);
    }
    protected override bool IsInputKey(Keys key) {
        switch(key&Keys.KeyCode) {
            case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down: case Keys.Home: case Keys.End: return true;
        }
        return base.IsInputKey(key);
    }
    protected override void OnKeyDown(KeyEventArgs e) {
        base.OnKeyDown(e);
        int step=e.Shift?10:1;
        switch(e.KeyCode) {
            case Keys.Left: case Keys.Down: Value-=step; break;
            case Keys.Right: case Keys.Up: Value+=step; break;
            case Keys.PageDown: Value-=10; break;
            case Keys.PageUp: Value+=10; break;
            case Keys.Home: Value=min; break;
            case Keys.End: Value=max; break;
            case Keys.Delete: case Keys.Back: Value=Default; break;
            default: return;
        }
        e.Handled=true;
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); dragging=false; Invalidate(); }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        if(Caption.Length>0) Theme.Label(g,Caption,Theme.Small,new Rectangle(0,0,40,Height),Theme.TextDim,TextFormatFlags.VerticalCenter);
        var t=Track;
        float cy=Height/2f;
        float span=Math.Max(1,max-min);
        float x=t.X+(shown-min)/span*t.Width;
        float o=t.X+(Math.Max(min,Math.Min(max,origin))-min)/span*t.Width;
        using(var path=Theme.Round(new RectangleF(t.X,cy-2,t.Width,4),2))
        using(var brush=new SolidBrush(Theme.Raised)) g.FillPath(brush,path);
        Color accent=Enabled ? Theme.Accent : Theme.TextOff;
        using(var brush=new SolidBrush(accent)) g.FillRectangle(brush,Math.Min(o,x),cy-2,Math.Abs(x-o),4);
        if(origin>min && origin<max) using(var pen=new Pen(Theme.TextOff)) g.DrawLine(pen,o,cy-6,o,cy+6);
        float r=dragging||hot||Focused ? 7.5f : 6.5f;
        using(var brush=new SolidBrush(Theme.Text)) g.FillEllipse(brush,x-r,cy-r,r*2,r*2);
        using(var pen=new Pen(accent,2f)) g.DrawEllipse(pen,x-r+1,cy-r+1,r*2-2,r*2-2);
        if(Focused && ShowFocusCues) using(var pen=new Pen(Color.FromArgb(120,Theme.Accent),2f)) g.DrawEllipse(pen,x-r-3,cy-r-3,r*2+6,r*2+6);
        Theme.Label(g,Text,Theme.MonoSmall,new Rectangle(t.Right+6,0,Width-t.Right-6,Height),Theme.Text,
            TextFormatFlags.VerticalCenter|TextFormatFlags.Right);
    }
}

// Timeline ruler and playhead. Click or drag to seek; Left/Right move 0.1 s (Shift 1 s).
sealed class Scrubber : Control {
#if M15
    internal Action<Graphics,Rectangle> MusicalRuler;
#endif
    int value, maximum=1;
    public int LeftInset=Lanes.Header, RightInset=Theme.Gap;
    public event EventHandler Scroll;
    public Scrubber() {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|ControlStyles.Selectable,true);
        TabStop=true;
        Height=34;
        Cursor=Cursors.IBeam;
        AccessibleRole=AccessibleRole.Slider;
        AccessibleName="再生位置";
    }
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Maximum { get { return maximum; } set { maximum=Math.Max(1,value); if(this.value>maximum) this.value=maximum; Invalidate(); } }
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value {
        get { return value; }
        set { int v=Math.Max(0,Math.Min(maximum,value)); if(v==this.value) return; this.value=v; Invalidate(); }
    }
    Rectangle Area { get { return new Rectangle(LeftInset,0,Math.Max(10,Width-LeftInset-RightInset),Height); } }
    void FromX(int x) {
        var a=Area;
        Value=(int)Math.Round(Math.Max(0,Math.Min(1,(x-a.X)/(double)a.Width))*maximum);
        if(Scroll!=null) Scroll(this,EventArgs.Empty);
    }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); if(e.Button==MouseButtons.Left) FromX(e.X); }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if(Capture && e.Button==MouseButtons.Left) FromX(e.X); }
    protected override bool IsInputKey(Keys key) {
        var k=key&Keys.KeyCode;
        return k==Keys.Left || k==Keys.Right || base.IsInputKey(key);
    }
    protected override void OnKeyDown(KeyEventArgs e) {
        base.OnKeyDown(e);
        int step=e.Shift?48000:4800;
        if(e.KeyCode==Keys.Left) Value-=step;
        else if(e.KeyCode==Keys.Right) Value+=step;
        else return;
        e.Handled=true;
        if(Scroll!=null) Scroll(this,EventArgs.Empty);
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;
        g.Clear(Theme.Base);
        var a=Area;
        using(var brush=new SolidBrush(Theme.Lane)) g.FillRectangle(brush,a.X,6,a.Width,Height-6);
        using(var pen=new Pen(Theme.Stroke)) g.DrawLine(pen,a.X,Height-1,a.Right,Height-1);
#if M15
        if(MusicalRuler!=null) MusicalRuler(g,a);
        else
#endif
        {
        double seconds=maximum/48000.0;
        double[] steps={0.1,0.25,0.5,1,2,5,10,15,30,60,120,300};
        double step=steps[steps.Length-1];
        foreach(double s in steps) if(a.Width/Math.Max(seconds/s,1e-9)>=72) { step=s; break; }
        using(var major=new Pen(Theme.TextOff))
        using(var minor=new Pen(Theme.Stroke)) {
            for(int i=0;i*step<=seconds+1e-9 && i<2000;i++) {
                float x=a.X+(float)(i*step/Math.Max(seconds,1e-9)*a.Width);
                g.DrawLine(major,x,Height-12,x,Height-1);
                float half=x+(float)(step/2/Math.Max(seconds,1e-9)*a.Width);
                if(half<a.Right) g.DrawLine(minor,half,Height-6,half,Height-1);
                double t=i*step;
                string label=step<1 ? String.Format("{0}:{1:00.0}",(int)(t/60),t%60) : String.Format("{0}:{1:00}",(int)(t/60),(int)Math.Round(t)%60);
                if(x+34<=a.Right) Theme.Label(g,label,Theme.MonoSmall,new Rectangle((int)x+3,6,70,16),Theme.TextDim,TextFormatFlags.Left);
            }
        }
        }
        float px=a.X+(float)(value/(double)maximum*a.Width);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var brush=new SolidBrush(Theme.Accent)) {
            g.FillPolygon(brush,new[]{new PointF(px-6,Height-14),new PointF(px+6,Height-14),new PointF(px,Height-5)});
            g.FillRectangle(brush,px-1,Height-6,2,6);
        }
        if(Focused && ShowFocusCues) Theme.FocusRing(g,new Rectangle(a.X-2,2,a.Width+4,Height-3),4);
        Theme.Label(g,"タイムライン",Theme.Small,new Rectangle(12,6,LeftInset-20,Height-6),Theme.TextDim,TextFormatFlags.VerticalCenter);
    }
}

// Layout constants shared by the ruler and the track rows so the waveform columns line up.
static class Lanes {
    public const int Header=304, RowHeight=96, Columns=1024;
}

// One track: header with controls on the left, arranged waveform on the right.
sealed class TrackRow : Control, IAnimated {
    public readonly Track Track;
    public readonly Toggle MuteToggle=new Toggle{Text="M",AccessibleName="消音"};
    public readonly Toggle SoloToggle=new Toggle{Text="S",AccessibleName="ソロ"};
    public readonly Fader Gain=new Fader{Minimum=0,Maximum=200,Default=100,Caption="音量",Width=170};
    public readonly Fader Pan=new Fader{Minimum=-100,Maximum=100,Default=0,Caption="パン",Width=170};
    public readonly GlassButton Remove=new GlassButton{Text="削除",Icon=Glyph.Close,IconOnly=true,Width=28,Height=24};
    public readonly int[] Peaks=new int[Lanes.Columns];
    public long[] ClipStarts=new long[0], ClipEnds=new long[0];
    public string[] ClipIds=new string[0];
    public string SelectedClip;
    public int Length=1, Index;
    public Action<TrackRow,int> Seeked;
    public Action<TrackRow> Picked;
    double position;
    bool selected;
    float select, level, levelTarget;
    public TrackRow(Track track,int index) {
        Track=track; Index=index;
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        BackColor=Theme.Card;
        Height=Lanes.RowHeight;
        Margin=new Padding(0,0,0,Theme.Gap);
        MuteToggle.OnColor=Theme.Mute;
        SoloToggle.OnColor=Theme.Solo;
        MuteToggle.Checked=track.Mute;
        SoloToggle.Checked=track.Solo;
        Gain.Value=track.Gain; Gain.Snap();
        Gain.Format=delegate(int v) { return v+"%"; };
        Pan.Origin=0;
        Pan.Value=track.Pan; Pan.Snap();
        Pan.Format=delegate(int v) { return v==0 ? "C" : (v<0 ? "L" : "R")+Math.Abs(v); };
        Gain.AccessibleName=track.Name+" 音量";
        Pan.AccessibleName=track.Name+" パン";
        Remove.AccessibleName=track.Name+" を削除";
        Gain.Width=Pan.Width=Lanes.Header-40;
        Controls.AddRange(new Control[]{MuteToggle,SoloToggle,Gain,Pan,Remove});
        foreach(Control c in Controls) c.GotFocus+=delegate { Pick(); };
    }
    protected override void OnLayout(LayoutEventArgs e) {
        base.OnLayout(e);
        Remove.Location=new Point(Lanes.Header-Remove.Width-22,10);
        SoloToggle.Location=new Point(Remove.Left-SoloToggle.Width-10,10);
        MuteToggle.Location=new Point(SoloToggle.Left-MuteToggle.Width-4,10);
        Gain.Location=new Point(14,Height-52);
        Pan.Location=new Point(14,Height-28);
    }
    [Browsable(false),DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected {
        get { return selected; }
        set { if(selected==value) return; selected=value; Motion.Start(this); }
    }
    public void SetLevel(float target) {
        target=Math.Max(0,Math.Min(1.2f,target));
        if(target==levelTarget && level==target) return;
        levelTarget=target;
        Motion.Start(this);
    }
    public bool Step() {
        if(IsDisposed) return false;
        select=Motion.Toward(select,selected?1:0,0.25f);
        // Meters rise fast and fall slowly, like a PPM ballistic.
        level=levelTarget>level ? Motion.Toward(level,levelTarget,0.6f) : Motion.Toward(level,levelTarget,0.12f);
        Invalidate(new Rectangle(0,0,Lanes.Header,Height));
        return select!=(selected?1:0) || level!=levelTarget;
    }
    public void SetPosition(double fraction) {
        if(fraction==position) return;
        var a=Wave;
        int before=a.X+(int)(position*a.Width), after=a.X+(int)(fraction*a.Width);
        position=fraction;
        Invalidate(new Rectangle(Math.Min(before,after)-2,0,Math.Abs(after-before)+5,Height));
    }
    public Rectangle Wave { get { return new Rectangle(Lanes.Header,6,Math.Max(10,Width-Lanes.Header-Theme.Gap),Height-12); } }
    void Pick() { if(Picked!=null) Picked(this); }
    protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);
        Pick();
        var a=Wave;
        if(e.Button==MouseButtons.Left && e.X>=a.X && Seeked!=null)
            Seeked(this,(int)Math.Round(Math.Max(0,Math.Min(1,(e.X-a.X)/(double)a.Width))*Length));
    }
    protected override void OnPaintBackground(PaintEventArgs e) {
        var g=e.Graphics;
        g.Clear(Theme.Base);
        var card=new Rectangle(0,0,Width,Height);
        Theme.Glass(g,card,Theme.Mix(Theme.Card,Theme.Raised,select*0.35f),8);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        if(select>0.01f)
            using(var brush=new SolidBrush(Color.FromArgb((int)(255*select),Theme.Accent)))
            using(var path=Theme.Round(new RectangleF(3,10,3,Height-20),1.5f)) g.FillPath(brush,path);
        Theme.Label(g,Track.Name,Theme.Bold,new Rectangle(14,8,Lanes.Header-120,20),Theme.Text,TextFormatFlags.Left|TextFormatFlags.VerticalCenter);
        string info=(Track.Channels==1?"モノ":"ステレオ")+"  ·  "+Theme.Clock(Track.Frames);
        Theme.Label(g,info,Theme.Small,new Rectangle(14,27,Lanes.Header-120,16),Theme.TextDim,TextFormatFlags.Left|TextFormatFlags.VerticalCenter);
        // Level guide derived from the arranged waveform at the playhead (not a device output meter).
        var m=new Rectangle(Lanes.Header-12,12,4,Height-24);
        using(var brush=new SolidBrush(Theme.Raised)) g.FillRectangle(brush,m);
        int h=(int)(Math.Min(1,level)*m.Height);
        if(h>0) using(var brush=new LinearGradientBrush(m,Theme.MeterHot,Theme.Meter,LinearGradientMode.Vertical))
            g.FillRectangle(brush,m.X,m.Bottom-h,m.Width,h);
    }
    protected override void OnPaint(PaintEventArgs e) {
        if(e.ClipRectangle.Right>=Lanes.Header) PaintWave(e.Graphics);
    }
    void PaintWave(Graphics g) {
        var a=Wave;
        using(var brush=new SolidBrush(Theme.Lane))
        using(var path=Theme.Round(a,6)) g.FillPath(brush,path);
        long length=Math.Max(1,Length);
        bool muted=Track.Mute;
        var clipFill=Color.FromArgb(muted?18:34,Theme.Wave);
        for(int i=0;i<ClipStarts.Length;i++) {
            float x0=a.X+(float)(ClipStarts[i]*(double)a.Width/length), x1=a.X+(float)(ClipEnds[i]*(double)a.Width/length);
            var r=new RectangleF(x0,a.Y+2,Math.Max(2,x1-x0),a.Height-4);
            bool pick=ClipIds[i]!=null && ClipIds[i]==SelectedClip;
            using(var path=Theme.Round(r,4)) {
                using(var brush=new SolidBrush(pick ? Color.FromArgb(46,Theme.Accent) : clipFill)) g.FillPath(brush,path);
                using(var pen=new Pen(pick ? Theme.Accent : Color.FromArgb(90,Theme.Wave),pick?1.6f:1f)) g.DrawPath(pen,path);
            }
        }
        int play=a.X+(int)(position*a.Width);
        float mid=a.Y+a.Height/2f, half=a.Height/2f-6;
        g.SmoothingMode=SmoothingMode.None;
        using(var lit=new Pen(muted ? Theme.TextOff : Theme.Wave))
        using(var dim=new Pen(muted ? Color.FromArgb(80,Theme.TextOff) : Theme.WaveDim)) {
            for(int x=0;x<a.Width;x++) {
                int c0=(int)((long)x*Lanes.Columns/a.Width), c1=Math.Max(c0+1,(int)((long)(x+1)*Lanes.Columns/a.Width));
                int peak=0;
                for(int c=c0;c<c1 && c<Lanes.Columns;c++) peak=Math.Max(peak,Peaks[c]);
                if(peak==0) continue;
                float y=(float)(half*Math.Sqrt(peak/32768.0));
                g.DrawLine(a.X+x<play?lit:dim,a.X+x,mid-y,a.X+x,mid+y);
            }
        }
        using(var pen=new Pen(Color.FromArgb(230,Color.White),1.5f)) g.DrawLine(pen,play,a.Y,play,a.Bottom);
    }
}

// Rounded card that hosts a titled group of controls in the side panel.
sealed class Card : Panel {
    public readonly FlowLayoutPanel Body=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.LeftToRight,WrapContents=true,BackColor=Color.Transparent};
    public string Title;
    public Card(string title) {
        Title=title;
        DoubleBuffered=true;
        BackColor=Theme.Card;
        Padding=new Padding(14,36,10,10);
        Margin=new Padding(0,0,0,Theme.Gap);
        Controls.Add(Body);
    }
    protected override void OnPaintBackground(PaintEventArgs e) {
        e.Graphics.Clear(Theme.Base);
        Theme.Glass(e.Graphics,new Rectangle(0,0,Width,Height),Theme.Card,8);
        Theme.Label(e.Graphics,Title,Theme.Bold,new Rectangle(14,10,Width-28,20),Theme.Text,TextFormatFlags.Left|TextFormatFlags.VerticalCenter);
    }
    public void Fit() {
        PerformLayout();
        Body.PerformLayout();
        int bottom=0;
        foreach(Control c in Body.Controls) if(c.Visible || !Body.Visible) bottom=Math.Max(bottom,c.Bottom+c.Margin.Bottom);
        Height=Padding.Top+Padding.Bottom+bottom;
    }
}

// Text line for the side panel (owner-drawn so it matches the card surface).
sealed class Caption : Control {
    public Color Ink=Theme.TextDim;
    public Caption(string text,int width) {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|ControlStyles.SupportsTransparentBackColor,true);
        BackColor=Color.Transparent;
        Text=text; Width=width; Height=20; Font=Theme.Small;
        Margin=new Padding(0,0,0,4);
    }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnPaint(PaintEventArgs e) {
        Theme.Label(e.Graphics,Text,Font,new Rectangle(0,0,Width,Height),Ink,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.WordBreak);
    }
}

// Fictional demo material for screenshots. Synthesised here, no third-party audio.
static class Demo {
    static Track Make(string name,int channels,double seconds,Func<double,double[]> wave) {
        int frames=(int)(seconds*48000);
        var data=new byte[frames*2*channels];
        for(int i=0;i<frames;i++) {
            double[] s=wave(i/48000.0);
            for(int c=0;c<channels;c++) {
                int v=(int)Math.Max(-32768,Math.Min(32767,Math.Round(s[Math.Min(c,s.Length-1)]*32767)));
                data[(i*channels+c)*2]=(byte)v;
                data[(i*channels+c)*2+1]=(byte)(v>>8);
            }
        }
        return new Track{Name=name,Channels=channels,Audio=data};
    }
    static double Hz(int note) { return 440*Math.Pow(2,(note-69)/12.0); }
    public static Mix Create() {
        const double beat=0.5, length=16;
        var rand=new Random(7);
        var noise=new double[48000];
        for(int i=0;i<noise.Length;i++) noise[i]=rand.NextDouble()*2-1;
        var mix=new Mix();
        mix.Add(Make("Beat_Groove.wav",2,length,delegate(double t) {
            double p=t%beat, bar=t%(beat*4);
            double kick=Math.Sin(2*Math.PI*(50+120*Math.Exp(-p*30))*p)*Math.Exp(-p*9)*0.85;
            double snare=(bar>=beat && bar<beat*2) || (bar>=beat*3) ? noise[(int)(p*48000)%noise.Length]*Math.Exp(-p*18)*0.55 : 0;
            double hat=noise[(int)(t*48000*3)%noise.Length]*Math.Exp(-((t%(beat/2))*60))*0.18;
            double v=t<1 ? 0 : kick+snare+hat;
            return new[]{v,v*0.96};
        }));
        int[] roots={40,40,45,43};
        mix.Add(Make("Bass_Line.wav",1,length,delegate(double t) {
            if(t<2) return new[]{0.0};
            int root=roots[(int)(t/(beat*8))%4];
            double p=t%(beat/2), f=Hz(root+((int)(t/(beat/2))%4==3?12:0));
            double s=Math.Sin(2*Math.PI*f*t)+0.4*Math.Sin(4*Math.PI*f*t);
            return new[]{s*0.42*Math.Min(1,p*80)*Math.Exp(-p*3)};
        }));
        int[][] chords={new[]{64,67,71},new[]{64,67,71},new[]{69,72,76},new[]{67,71,74}};
        mix.Add(Make("Pad_Chords.wav",2,length,delegate(double t) {
            var c=chords[(int)(t/(beat*8))%4];
            double env=Math.Min(1,t/3)*(0.55+0.45*Math.Sin(2*Math.PI*t/4))*Math.Min(1,(length-t)*1.5);
            double l=0,r=0;
            foreach(int n in c) { l+=Math.Sin(2*Math.PI*Hz(n)*t); r+=Math.Sin(2*Math.PI*Hz(n)*1.003*t); }
            return new[]{l*0.11*env,r*0.11*env};
        }));
        int[] melody={76,79,81,79,76,74,72,74,76,-1,79,83,81,-1,79,76};
        mix.Add(Make("Lead_Melody.wav",1,length,delegate(double t) {
            if(t<8) return new[]{0.0};
            int step=(int)((t-8)/beat)%melody.Length;
            double p=(t-8)%beat;
            if(melody[step]<0) return new[]{0.0};
            double f=Hz(melody[step]);
            return new[]{(Math.Sin(2*Math.PI*f*t)+0.25*Math.Sin(6*Math.PI*f*t))*0.36*Math.Min(1,p*60)*Math.Exp(-p*2.2)};
        }));
        mix[1].Gain=90; mix[2].Gain=75; mix[2].Pan=-25; mix[3].Pan=20;
        return mix;
    }
}

static class Styled {
    // Dark owner-drawn drop-down list that matches the cards.
    public static void Combo(ComboBox box) {
        box.FlatStyle=FlatStyle.Flat;
        box.BackColor=Theme.Raised;
        box.ForeColor=Theme.Text;
        box.DrawMode=DrawMode.OwnerDrawFixed;
        box.ItemHeight=22;
        box.Margin=new Padding(0,0,0,8);
        box.DrawItem+=delegate(object sender,DrawItemEventArgs e) {
            bool chosen=(e.State&DrawItemState.Selected)!=0;
            using(var brush=new SolidBrush(chosen ? Theme.Mix(Theme.Raised,Theme.Accent,0.35f) : Theme.Raised)) e.Graphics.FillRectangle(brush,e.Bounds);
            if(e.Index>=0)
                Theme.Label(e.Graphics,box.GetItemText(box.Items[e.Index]),box.Font,new Rectangle(e.Bounds.X+6,e.Bounds.Y,e.Bounds.Width-8,e.Bounds.Height),
                    Theme.Text,TextFormatFlags.VerticalCenter|TextFormatFlags.Left);
        };
    }
}

// Transport time display: position, length and play state in one glass chip.
sealed class Readout : Control {
    string time="00:00.000", total="00:00.000";
    bool running;
    public Readout() {
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw|ControlStyles.SupportsTransparentBackColor,true);
        BackColor=Color.Transparent;
        Size=new Size(276,44);
        AccessibleRole=AccessibleRole.StaticText;
    }
    public void Set(string position,string length,bool playing) {
        if(position==time && length==total && playing==running) return;
        time=position; total=length; running=playing;
        AccessibleName=(playing?"再生中 ":"停止 ")+position+" / "+length;
        Invalidate();
    }
    public bool Running { get { return running; } }
    protected override void OnPaint(PaintEventArgs e) {
        var g=e.Graphics;
        Theme.Glass(g,new Rectangle(0,0,Width,Height),Theme.Card,8);
        var size=TextRenderer.MeasureText(g,time,Theme.Mono,new Size(1000,Height),TextFormatFlags.NoPadding);
        Theme.Label(g,time,Theme.Mono,new Rectangle(12,0,size.Width+4,Height),running?Theme.Text:Theme.Lighten(Theme.TextDim,0.25f),TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
        Theme.Label(g,"/ "+total,Theme.MonoSmall,new Rectangle(18+size.Width,0,110,Height),Theme.TextDim,TextFormatFlags.VerticalCenter);
        var chip=new RectangleF(Width-66,(Height-22)/2f,56,22);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var path=Theme.Round(chip,11))
        using(var brush=new SolidBrush(running?Theme.Wave:Theme.Raised)) g.FillPath(brush,path);
        Theme.Label(g,running?"再生中":"停止",Theme.Small,Rectangle.Round(chip),running?Theme.AccentText:Theme.TextDim,
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
    }
}
