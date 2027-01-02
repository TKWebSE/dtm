using System;
using System.Drawing;
using System.Windows.Forms;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;

sealed partial class Studio : Form {
    internal Mix mix=new Mix();
    readonly Player player=new Player();
    readonly Timer timer=new Timer{Interval=40};
    readonly FlowLayoutPanel lanes=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoScroll=true,
        FlowDirection=FlowDirection.TopDown,WrapContents=false,BackColor=Theme.Base,Padding=new Padding(Theme.Gap,4,0,Theme.Gap)};
    readonly Scrubber seek=new Scrubber{Dock=DockStyle.Top};
    readonly Label status=new Label{Dock=DockStyle.Bottom,Height=28,TextAlign=ContentAlignment.MiddleLeft,
        BackColor=Theme.BaseTop,ForeColor=Theme.TextDim,Font=Theme.Small,UseMnemonic=false};
    readonly FlowLayoutPanel bar=new FlowLayoutPanel{WrapContents=false,BackColor=Theme.BaseTop};
    readonly FlowLayoutPanel transport=new FlowLayoutPanel{WrapContents=false,BackColor=Theme.BaseTop};
    readonly Panel header=new Panel{Dock=DockStyle.Top,Height=64,BackColor=Theme.BaseTop};
    readonly Panel side=new Panel{Dock=DockStyle.Right,Width=SideWidth,BackColor=Theme.Base};
    readonly FlowLayoutPanel cards=new FlowLayoutPanel{FlowDirection=FlowDirection.TopDown,WrapContents=false,
        AutoScroll=true,BackColor=Theme.Base,Padding=new Padding(0,4,0,0)};
    readonly Card projectCard=new Card("プロジェクト"), trackCard=new Card("選択中のトラック");
    readonly Caption projectInfo=new Caption("",CardWidth-24), trackInfo=new Caption("",CardWidth-24);
    readonly Readout clock=new Readout();
    GlassButton play, panelToggle;
    const int SideWidth=312, CardWidth=288;
    float sideShown=1, sideTarget=1;
    int pick=-1;
    int frame;
    bool dirty;
    string file;
#if M15
    string fault;
    internal Studio(Player output=null) {
        if(output!=null) player=output;
#else
    internal Studio() {
#endif
        Text=Theme.AppName+"   /   48 kHz   •   PCM 16";
        Font=Theme.Ui;
        BackColor=Theme.Base; ForeColor=Theme.Text;
        ClientSize=new Size(1320,800); MinimumSize=new Size(1040,600);
        KeyPreview=false;
        Theme.Smooth(lanes); Theme.Smooth(cards);
        var center=new Panel{Dock=DockStyle.Fill,BackColor=Theme.Base};
        center.Controls.Add(lanes);
        center.Controls.Add(seek);
        side.Controls.Add(cards);
        side.Resize+=(o,e)=>LayoutSide();
        Controls.AddRange(new Control[]{center,side,status,header});
        header.Controls.AddRange(new Control[]{bar,transport});
        header.Paint+=PaintHeader;
        header.Layout+=(o,e)=>LayoutHeader();
        lanes.Paint+=PaintEmpty;
        lanes.Resize+=(o,e)=>FitRows();
        lanes.Layout+=(o,e)=>AlignRuler();
        Tool(bar,"新規",()=>{ if(CanLeave()) ResetMix(new Mix(),null); });
        Tool(bar,"開く",Open);
        Tool(bar,"保存",()=>Save(false,false));
        Tool(bar,"別名保存",()=>Save(false,true));
        var add=Tool(bar,"＋ WAV",Import);
        add.Primary=true;
        Tool(bar,"WAV 出力",()=>Save(true,true));
        var home=Tool(transport,"先頭",()=>Jump(0));
        home.Icon=Glyph.ToStart; home.IconOnly=true; home.Round=true; home.Size=new Size(40,40);
        play=Tool(transport,"再生 / 停止",Toggle);
        play.Icon=Glyph.Play; play.IconOnly=true; play.Round=true; play.Primary=true; play.Size=new Size(48,48);
        home.Margin=new Padding(0,4,8,0); play.Margin=new Padding(0,2,12,0);
        clock.Margin=new Padding(0,2,0,0);
        transport.Controls.Add(clock);
        panelToggle=Tool(header,"パネル",ToggleSide);
        panelToggle.Icon=Glyph.Panel;
        panelToggle.Fit();
        foreach(var b in new[]{home,play,panelToggle}) b.BackColor=Theme.BaseTop;
        var tips=new ToolTip();
        tips.SetToolTip(home,"先頭へ (Ctrl+Home)");
        tips.SetToolTip(play,"再生 / 停止 (Space)");
        tips.SetToolTip(panelToggle,"サイドパネルの表示切替 (Ctrl+I)");
        tips.SetToolTip(seek,"クリック・ドラッグで再生位置を移動。←→で0.1秒、Shift+←→で1秒");
        projectCard.Body.Controls.Add(projectInfo);
        projectInfo.Height=58;
        trackCard.Body.Controls.Add(trackInfo);
        trackInfo.Height=58;
        AddCard(trackCard);
#if M15
        SetupEditor(bar);
        SetupArrangement(center);
        sideShown=sideTarget=0;
        side.Visible=cards.Visible=false;
        side.Width=0;
        add.Primary=false;
#endif
        AddCard(projectCard);
        bar.ControlAdded+=(o,e)=>LayoutHeader();
        LayoutHeader();
        seek.Scroll+=(o,e)=>Safe(()=>Jump(seek.Value));
#if M15
        timer.Tick+=(o,e)=>Poll();
#else
        timer.Tick+=(o,e)=>Safe(()=>{
            frame=Math.Min(player.Position,mix.Frames);
            if(frame>=mix.Frames) Stop();
            UpdateTime();
        });
#endif
        FormClosing+=(o,e)=>{ e.Cancel=true; Safe(()=>{ Stop(); e.Cancel=!CanLeave(); }); };
        FormClosed+=(o,e)=>timer.Dispose();
        RefreshTracks();
    }
    protected override void OnHandleCreated(EventArgs e) {
        base.OnHandleCreated(e);
        Theme.DarkTitle(Handle);
    }
    // Side-panel cards are added top to bottom in call order.
    void AddCard(Card card) {
        card.Width=CardWidth;
        cards.Controls.Add(card);
        card.Fit();
    }
    void LayoutSide() {
        cards.SetBounds(side.Width-SideWidth+12,0,SideWidth-12,side.Height);
    }
    void FitCards() {
        foreach(Control c in cards.Controls) { var card=c as Card; if(card!=null) card.Fit(); }
    }
    internal bool SideOpen { get { return sideTarget>0; } }
    internal void ToggleSide() {
        sideTarget=sideTarget>0 ? 0 : 1;
        if(sideTarget>0) { side.Visible=true; cards.Visible=true; }
        Motion.Start(new SideMotion(this));
    }
    sealed class SideMotion : IAnimated {
        readonly Studio ui;
        public SideMotion(Studio owner) { ui=owner; }
        public bool Step() {
            if(ui.IsDisposed) return false;
            ui.sideShown=Motion.Toward(ui.sideShown,ui.sideTarget,0.25f);
            ui.side.Width=(int)Math.Round(SideWidth*ui.sideShown);
            if(ui.sideShown==0) { ui.cards.Visible=false; ui.side.Visible=false; }
            return ui.sideShown!=ui.sideTarget;
        }
    }
    void LayoutHeader() {
        if(panelToggle==null) return;
        int h=header.Height;
        bar.Size=bar.GetPreferredSize(Size.Empty);
        transport.Size=transport.GetPreferredSize(Size.Empty);
        bar.Location=new Point(116,(h-bar.Height)/2);
        // Narrow windows: the panel toggle drops its label before anything overlaps.
        bool compact=header.Width<bar.Right+transport.Width+150;
        if(panelToggle.IconOnly!=compact) {
            panelToggle.IconOnly=compact;
            if(compact) panelToggle.Size=new Size(36,32); else panelToggle.Fit();
            panelToggle.Invalidate();
        }
        panelToggle.Location=new Point(header.Width-panelToggle.Width-16,(h-panelToggle.Height)/2);
        int x=Math.Max(bar.Right+24,(header.Width-transport.Width)/2);
        x=Math.Min(x,panelToggle.Left-transport.Width-16);
        transport.Location=new Point(Math.Max(bar.Right+12,x),(h-transport.Height)/2);
    }
    void PaintHeader(object sender,PaintEventArgs e) {
        var g=e.Graphics;
        using(var pen=new Pen(Theme.Stroke)) g.DrawLine(pen,0,header.Height-1,header.Width,header.Height-1);
        g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using(var brush=new SolidBrush(Theme.Accent)) {
            int[] bars={8,16,24,12,18};
            for(int i=0;i<bars.Length;i++) g.FillRectangle(brush,18+i*5,header.Height/2-bars[i]/2,3,bars[i]);
        }
        Theme.Label(g,Theme.AppName,Theme.Bold,new Rectangle(48,0,66,header.Height),Theme.Text,TextFormatFlags.VerticalCenter|TextFormatFlags.Left);
    }
    void PaintEmpty(object sender,PaintEventArgs e) {
        if(lanes.Controls.Count>0) return;
        var r=new Rectangle(lanes.ClientSize.Width/2-220,lanes.ClientSize.Height/2-70,440,140);
        Theme.Glass(e.Graphics,r,Theme.Card,10);
        GlassButton.Draw(e.Graphics,Glyph.Plus,new Rectangle(r.X+r.Width/2-9,r.Y+22,18,18),Theme.Accent);
        Theme.Label(e.Graphics,"トラックがありません",Theme.Bold,new Rectangle(r.X,r.Y+50,r.Width,24),Theme.Text,TextFormatFlags.HorizontalCenter);
        Theme.Label(e.Graphics,"MIDI または WAV を追加するか、プロジェクトを開きます。",Theme.Small,
            new Rectangle(r.X+16,r.Y+80,r.Width-32,40),Theme.TextDim,TextFormatFlags.HorizontalCenter|TextFormatFlags.WordBreak);
    }
    void FitRows() {
        int w=lanes.ClientSize.Width-lanes.Padding.Horizontal-Theme.Gap;
        foreach(Control row in lanes.Controls) row.Width=Math.Max(Lanes.Header+120,w);
        lanes.Invalidate();
        AlignRuler();
    }
    void AlignRuler() {
        seek.LeftInset=Lanes.Header+lanes.Padding.Left;
        seek.RightInset=lanes.Width-lanes.ClientSize.Width+Theme.Gap*2;
        seek.Invalidate();
    }
    // Every visible command, wherever it sits in the layout.
    internal IEnumerable<Control> Everything(Control root) {
        foreach(Control c in root.Controls) {
            yield return c;
            foreach(var inner in Everything(c)) yield return inner;
        }
    }
    internal Button Command(string text) {
        foreach(var c in Everything(this)) { var b=c as Button; if(b!=null && b.Text==text) return b; }
        return null;
    }
    internal Scrubber Seek { get { return seek; } }
    internal TrackRow Row(int index) { return (TrackRow)lanes.Controls[index]; }
    GlassButton Tool(Control panel,string text,Action action) {
        var b=new GlassButton{Text=text};
        b.Fit();
        b.Click+=(o,e)=>Safe(action);
        panel.Controls.Add(b);
        return b;
    }
    void Safe(Action a) {
        try { a(); } catch(Exception ex) {
            try { Stop(); } catch(Exception cleanup) { ex=new AggregateException(ex,cleanup); }
            string reason=ex is UnauthorizedAccessException ? "書き込み・読み取り権限を確認してください。" :
                ex is InvalidDataException || ex is EndOfStreamException ? "データ形式や長さを確認してください。WAV は 48 kHz・16 bit PCM のみ対応です。" :
                ex is IOException ? "ファイルの競合、空き容量、使用状況を確認してください。" :
                "操作に失敗しました。";
            MessageBox.Show(this,reason+"\n"+ex.Message,Theme.AppName,MessageBoxButtons.OK,MessageBoxIcon.Error);
        }
    }
    Button ButtonFor(Control panel,string text,Action action) {
        var b=Tool(panel,text,action);
        b.Margin=new Padding(0,0,6,6);
        return b;
    }
    internal static bool ResolveChanges(DialogResult choice,Func<bool> save) {
        return choice==DialogResult.No || (choice==DialogResult.Yes && save());
    }
    bool CanLeave() {
        if(!dirty) return true;
        var choice=MessageBox.Show(this,"変更を保存しますか？\n「いいえ」で変更を破棄します。",Theme.AppName,
            MessageBoxButtons.YesNoCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button3);
        return ResolveChanges(choice,()=>Save(false,false));
    }
    internal void ResetMix(Mix next,string path) {
#if M15
        fault=null;
#endif
        Stop(); mix=next; file=path; frame=0; dirty=false;
#if M15
        model=null;
        RebuildModel();
        ResetHistory();
#endif
        RefreshTracks();
    }
#if M15
    internal void OpenFile(string path) {
        if(!string.Equals(Path.GetExtension(path),".dtm2",StringComparison.OrdinalIgnoreCase)) {
            ResetMix(Project.Load(path),null);
            model.NeedsNewFile=true;
            dirty=true;
            UpdateTime();
            return;
        }
        var loaded=Dtm2.Load(path);
        Stop();
        mix=loaded.Mix; model=loaded.Model; file=model.NeedsNewFile ? null : path;
        frame=0; dirty=false; fault=null;
        ResetHistory();
        RefreshTracks();
    }
#endif
    void Open() {
        Stop();
#if M15
        using(var d=new OpenFileDialog{Filter="DTM2 / DTM1|*.dtm2;*.dtm"}) {
            if(d.ShowDialog(this)==DialogResult.OK && CanLeave()) OpenFile(d.FileName);
        }
#else
        using(var d=new OpenFileDialog{Filter="DTM|*.dtm"}) {
            if(d.ShowDialog(this)==DialogResult.OK && CanLeave()) ResetMix(Project.Load(d.FileName),d.FileName);
        }
#endif
    }
    void Import() {
#if M15
        RequirePlain();
#endif
        Stop();
        using(var d=new OpenFileDialog{Filter="PCM 16 bit / 48 kHz|*.wav",Multiselect=true}) {
            if(d.ShowDialog(this)!=DialogResult.OK) return;
            var next=new Mix(); next.AddRange(mix);
            foreach(string path in d.FileNames) next.Import(path);
            mix=next; dirty=true;
#if M15
            RebuildModel();
            CommitEdit();
#endif
            RefreshTracks();
        }
    }
#if M15
    internal Func<string> PickProjectPath;
#endif
    internal bool Save(bool export,bool choose) {
#if M15
        if(Locked) return false;
#endif
        if(!export && !choose && !dirty && file!=null && File.Exists(file)) return true;
        Stop();
        string path=file;
        if(choose || path==null) {
            if(export && PickExportPath!=null) {
                path=PickExportPath(ExportStart());
                if(path==null) return false;
            } else
#if M15
            if(!export && PickProjectPath!=null) {
                path=PickProjectPath();
                if(path==null) return false;
            } else
            using(var d=new SaveFileDialog{Filter=export?"WAV|*.wav":"DTM2|*.dtm2",OverwritePrompt=false}) {
#else
            using(var d=new SaveFileDialog{Filter=export?"WAV|*.wav":"DTM|*.dtm",OverwritePrompt=false}) {
#endif
                string start=export ? ExportStart() : null;
                if(start!=null) d.InitialDirectory=start;
                if(d.ShowDialog(this)!=DialogResult.OK) return false;
                path=d.FileName;
            }
        }
        bool replace=!export && File.Exists(path);
#if M15
        if(replace && model.NeedsNewFile) throw new IOException("旧形式の移行には新しいファイル名を指定してください。");
#endif
        if(replace && MessageBox.Show(this,path+"\n既存のファイルを置き換えますか？",Theme.AppName,
            MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
            return false;
#if M15
        if(!export) Dtm2.Save(path,mix,model,replace);
        else Project.Save(path,mix,true,false);
#else
        Project.Save(path,mix,export,replace);
#endif
        if(!export) { dirty=false; file=path; }
        else lastExport=Path.GetDirectoryName(Path.GetFullPath(path));
        UpdateTime();
        return true;
    }
    string lastExport;
    internal Func<string,string> PickExportPath;
    // WAV export opens in the folder used last in this session, otherwise in Windows "Music".
    internal string ExportStart() {
        if(lastExport!=null && Directory.Exists(lastExport)) return lastExport;
        return MusicFolder();
    }
    // Known Music folder (follows OneDrive or other redirection); Documents if Music is missing or unreadable.
    internal static string MusicFolder() {
        foreach(var folder in new[]{Environment.SpecialFolder.MyMusic,Environment.SpecialFolder.MyDocuments}) {
            try {
                string path=Environment.GetFolderPath(folder,Environment.SpecialFolderOption.DoNotVerify);
                if(!String.IsNullOrEmpty(path) && Directory.Exists(path)) return path;
            } catch(Exception) { }
        }
        return null;
    }
#if M15
    internal void Poll() {
        if(!player.Running) return;
        try {
            frame=player.Position;
            if(frame>=mix.Frames && !player.Pending && !seek.Capture) Stop();
            else UpdateTime();
        } catch(Exception ex) {
            timer.Stop();
            fault="出力停止 / "+ex.Message+" "+ex.InnerException?.Message;
            try { player.Dispose(); } catch(Exception cleanup) { fault+=" / "+cleanup.Message; }
            UpdateTime();
        }
    }
#endif
    void Stop() {
#if M15
        try { if(player.Running) frame=Math.Min(mix.Frames,player.Position); }
        catch(Exception ex) {
            fault="出力停止 / "+ex.Message+" "+ex.InnerException?.Message;
            timer.Stop();
            UpdateTime();
            throw;
        }
#else
        if(player.Running) frame=Math.Min(mix.Frames,player.Position);
#endif
        timer.Stop(); player.Dispose(); UpdateTime();
    }
    internal void Jump(int target) {
#if M15
        if(player.Running) {
            player.Seek(Math.Min(mix.Frames,target));
            UpdateTime();
            return;
        }
#endif
        bool resume=player.Running;
        Stop(); frame=target;
        if(resume && frame<mix.Frames) Toggle();
        UpdateTime();
    }
    internal void Toggle() {
        if(player.Running) { Stop(); return; }
        if(mix.Frames==0) return;
        if(frame>=mix.Frames) frame=0;
#if M15
        fault=null;
#endif
        player.Start(mix,frame); timer.Start(); UpdateTime();
    }
    void Changed() {
        dirty=true;
#if M15
        if(player.Running) player.Change(mix);
#else
        if(player.Running) Safe(()=>Jump(Math.Min(player.Position,mix.Frames)));
#endif
        UpdateTime();
    }
    void UpdateTime() {
#if M15
        if(!seek.Capture || !player.Running)
#endif
            seek.Value=Math.Min(frame,seek.Maximum);
        bool running=player.Running;
        status.Text=String.Format("   {0}    {1:F2} / {2:F2} 秒     |     {3}   {4}      Space 再生/停止（ボタン・入力欄以外）    Ctrl+S 保存    Ctrl+I パネル",
            running?"再生中":"停止",frame/48000.0,mix.Frames/48000.0,
            Path.GetFileName(file)??"新規",dirty?"* 未保存":"");
        clock.Set(Theme.Clock(seek.Value),Theme.Clock(mix.Frames),running);
        if(play!=null && play.Icon!=(running?Glyph.Stop:Glyph.Play)) { play.Icon=running?Glyph.Stop:Glyph.Play; play.Invalidate(); }
#if M15
        UpdateActions();
        Text=(Arranged?Theme.AppName+"   /   クリップ配置・DTM2保存対応   /   ":Theme.AppName+"   /   ")+(fault ?? player.Status)+(player.Pending?"   シーク待機中":"");
#endif
        int length=seek.Maximum;
        double at=seek.Value/(double)length;
        bool solo=mix.Exists(t=>t.Solo);
#if M15
        solo|=mix.Plan!=null && mix.Plan.MidiSolo;
#endif
        foreach(Control c in lanes.Controls) {
            var row=c as TrackRow;
            if(row==null) continue;
            row.SetPosition(at);
            float level=0;
            if(running && !row.Track.Mute && (!solo || row.Track.Solo)) {
                int col=(int)Math.Min(Lanes.Columns-1,(long)seek.Value*Lanes.Columns/length);
                level=(float)Math.Sqrt(row.Peaks[col]/32768.0)*row.Track.Gain/100f;
            }
            row.SetLevel(level);
        }
        UpdateInfo();
    }
    void UpdateInfo() {
        int bytes=0;
        foreach(var t in mix) bytes+=t.Audio.Length;
        int totalTracks=mix.Count;
#if M15
        if(model!=null) totalTracks+=model.Midi.Tracks.Length;
#endif
        projectInfo.Text=String.Format("{0}\n{1} トラック  ·  {2}  ·  {3:F1} / 64 MiB\n48 kHz  ·  16 bit PCM  ·  ステレオ出力",
            Path.GetFileName(file)??"新規プロジェクト",totalTracks,Theme.Clock(mix.Frames),bytes/1048576.0);
#if M15
        if(model!=null && selectedTrack!=0) {
            foreach(var t in model.Midi.Tracks) if(t.Id==selectedTrack) {
                trackInfo.Text=t.Name+"   Ch "+(t.Channel+1)+"\n共有内蔵音源（打楽器の区別なし）\n音量 "+t.Gain+"%";
                return;
            }
        }
#endif
        if(pick>=0 && pick<mix.Count) {
            var t=mix[pick];
            trackInfo.Text=String.Format("{0}\n{1}  ·  {2}\n音量 {3}%  ·  パン {4}{5}{6}",t.Name,t.Channels==1?"モノ":"ステレオ",
                Theme.Clock(t.Frames),t.Gain,t.Pan==0?"C":(t.Pan<0?"L":"R")+Math.Abs(t.Pan),t.Mute?"  ·  消音":"",t.Solo?"  ·  ソロ":"");
        } else trackInfo.Text="トラック名か波形をクリックすると、ここに詳細が出ます。";
    }
    void SelectTrack(int index) {
#if M15
        SelectMidi(0,0);
#endif
        pick=index;
        foreach(Control c in lanes.Controls) { var row=c as TrackRow; if(row!=null) row.Selected=row.Index==index; }
        UpdateInfo();
    }
    partial void DecorateRow(TrackRow row);
    partial void LaneClicked(TrackRow row,int target);
    void RefreshTracks() {
#if M15
        RefreshChoices();
        if(committed==null) ResetHistory();
#endif
        lanes.SuspendLayout();
        while(lanes.Controls.Count>0) lanes.Controls[0].Dispose();
        int length=mix.Frames;
#if M15
        length=ArrangementLength(length);
#endif
        seek.Maximum=Math.Max(1,length);
        frame=Math.Min(frame,length);
        if(pick>=mix.Count) pick=mix.Count-1;
        if(pick<0 && mix.Count>0) pick=0;
        for(int index=0;index<mix.Count;index++) {
            var t=mix[index];
            var row=new TrackRow(t,index);
            row.Length=Math.Max(1,length);
            var gain=row.Gain; var pan=row.Pan; var mute=row.MuteToggle; var solo=row.SoloToggle;
#if M15
            WatchGain(gain,v=>{ t.Gain=v; CommitEdit(); Changed(); });
            mute.CheckedChanged+=(o,e)=>{ if(!Locked) { t.Mute=mute.Checked; CommitEdit(); Changed(); row.Invalidate(); } };
            solo.CheckedChanged+=(o,e)=>{ if(!Locked) { t.Solo=solo.Checked; CommitEdit(); Changed(); } };
            pan.ValueChanged+=(o,e)=>{ if(!Locked) { t.Pan=pan.Value; Changed(); } };
#else
            gain.ValueChanged+=(o,e)=>{t.Gain=gain.Value; Changed();};
            pan.ValueChanged+=(o,e)=>{t.Pan=pan.Value; Changed();};
            mute.CheckedChanged+=(o,e)=>{t.Mute=mute.Checked; Changed(); row.Invalidate();};
            solo.CheckedChanged+=(o,e)=>{t.Solo=solo.Checked; Changed();};
#endif
#if M15
            Peaks(t,length,row.Peaks);
#else
            int[] peaks=row.Peaks;
            for(int i=0;i<t.Frames;i++) {
                int x=(int)(i*(long)Lanes.Columns/Math.Max(1,length));
                for(int c=0;c<t.Channels;c++)
                    peaks[x]=Math.Max(peaks[x],Math.Abs((int)BitConverter.ToInt16(t.Audio,2*(i*t.Channels+c))));
            }
            row.ClipStarts=new long[]{0};
            row.ClipEnds=new long[]{t.Frames};
            row.ClipIds=new string[]{null};
#endif
            DecorateRow(row);
            row.Seeked=(r,target)=>Safe(()=>{ LaneClicked(r,target); Jump(target); });
            row.Picked=r=>SelectTrack(r.Index);
            row.Remove.Click+=(o,e)=>Safe(()=>{
#if M15
                RequirePlain();
#endif
                Stop(); mix.Remove(t); dirty=true;
#if M15
                RebuildModel();
                CommitEdit();
#endif
                RefreshTracks();
            });
#if M15
            row.Remove.Enabled=!Arranged;
#endif
#if M15
            row.Selected=selectedTrack==0 && index==pick;
#else
            row.Selected=index==pick;
#endif
            lanes.Controls.Add(row);
        }
#if M15
        BuildMidiRows();
#endif
        lanes.ResumeLayout();
        FitRows();
        FitCards();
        UpdateTime();
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys key) {
#if M15
        if((key==Keys.Escape || key==(Keys.Control|Keys.Z)) && CancelMidiDrag()) return true;
        if((key==(Keys.Control|Keys.Z) || key==(Keys.Control|Keys.Y)) && !ClipKeys)
            return base.ProcessCmdKey(ref msg,key);
        if(key==(Keys.Control|Keys.Z) || key==(Keys.Control|Keys.Y)) {
            Safe(()=>Edit(key==(Keys.Control|Keys.Z)?"undo":"redo"));
            return true;
        }
        if(ActiveControl is ComboBox && key==Keys.Space) return base.ProcessCmdKey(ref msg,key);
#endif
        if(key==Keys.Space && !(ActiveControl is TextBoxBase) && !(ActiveControl is ButtonBase) && !(ActiveControl is NumericUpDown)) { Safe(Toggle); return true; }
        if(key==(Keys.Control|Keys.S)) { Safe(()=>Save(false,false)); return true; }
        if(key==(Keys.Control|Keys.I)) { ToggleSide(); return true; }
        if(key==(Keys.Control|Keys.Home)) { Safe(()=>Jump(0)); return true; }
        return base.ProcessCmdKey(ref msg,key);
    }
    // Renders the window with fictional synthesized material, for README screenshots and review.
    internal static void Snapshot(string path) {
        Motion.Reduced=true;
        using(var studio=new Studio()) {
            // Borderless so a small CI desktop does not clamp the window below its design size.
            studio.FormBorderStyle=FormBorderStyle.None;
            studio.StartPosition=FormStartPosition.Manual;
            studio.Location=new Point(0,0);
            studio.ResetMix(Demo.Create(),null);
            studio.file="Demo_Song.dtm2";
            studio.Show();
            studio.ForceSize(1320,800);
            Application.DoEvents();
            studio.Snap();
            studio.Jump(6*48000+12000);
            studio.SelectTrack(1);
            studio.UpdateTime();
            Application.DoEvents();
            using(var bmp=new Bitmap(studio.ClientSize.Width,studio.ClientSize.Height)) {
                studio.DrawToBitmap(bmp,new Rectangle(Point.Empty,studio.ClientSize));
                bmp.Save(path,System.Drawing.Imaging.ImageFormat.Png);
            }
            studio.dirty=false;
            studio.Close();
        }
    }
    partial void Snap();
    bool unclamped;
    [StructLayout(LayoutKind.Sequential)] struct MinMaxInfo { public Point Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack; }
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,int flags);
    protected override void WndProc(ref Message m) {
        base.WndProc(ref m);
        // Snapshot only: let the window exceed a small CI desktop (WM_GETMINMAXINFO).
        if(unclamped && m.Msg==0x24) {
            var info=(MinMaxInfo)Marshal.PtrToStructure(m.LParam,typeof(MinMaxInfo));
            info.MaxTrack=info.MaxSize=new Point(8192,8192);
            Marshal.StructureToPtr(info,m.LParam,false);
        }
    }
    void ForceSize(int width,int height) {
        unclamped=true;
        try { SetWindowPos(Handle,IntPtr.Zero,0,0,width,height,0x0014); } catch(Exception) { }
        if(ClientSize.Width<width || ClientSize.Height<height) ClientSize=new Size(width,height);
    }
    [STAThread] static void Main(string[] args) {
#if M15
        ApplicationConfiguration.Initialize();
        if(args.Length==1 && args[0].StartsWith("--test",StringComparison.Ordinal)) {
            Checks.Run(args[0]=="--test-device");
            return;
        }
#else
        Application.EnableVisualStyles();
#endif
        if(args.Length==2 && args[0]=="--snapshot") { Snapshot(args[1]); return; }
        using(var studio=new Studio()) {
            if(args.Length==1 && args[0]=="--smoke")
                studio.Shown+=(o,e)=>studio.BeginInvoke(new Action(studio.Close));
            Application.Run(studio);
        }
    }
}
