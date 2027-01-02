using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Dtm.Editing;

sealed partial class Studio {
    readonly ComboBox clips=new(){Width=258,DropDownStyle=ComboBoxStyle.DropDownList};
    ProjectModel model;
    bool Arranged => model!=null && (model.Edited || model.Custom);
    const long UiLimit=ProjectModel.PlaybackLimit;
    sealed record Choice(Clip Item) {
        public override string ToString() => $"{Item.TrackId}  {Item.Start/48000.0:F3} – {Item.End/48000.0:F3} 秒";
    }
    Button undo,redo,split,trim,move;
    FlowLayoutPanel actions;
    internal bool ClipKeys => ActiveControl is not (ComboBox or NumericUpDown or TextBoxBase or Fader);
    void UpdateActions() {
        bool ready=!Locked && clips.SelectedItem!=null;
        split.Enabled=trim.Enabled=move.Enabled=ready;
        undo.Enabled=!Locked && undoStates.Count>0;
        redo.Enabled=!Locked && redoStates.Count>0;
        UpdateArrangement();
        foreach(Control b in actions.Controls)
            if(b.Text=="＋ WAV") b.Enabled=!Locked && !Arranged;
            else if(b.Text is "新規" or "開く" or "保存" or "別名保存" or "WAV 出力") b.Enabled=!Locked;
    }
    void SetupEditor(FlowLayoutPanel bar) {
        actions=bar;
        var card=new Card("クリップ編集");
        var tools=card.Body;
        Styled.Combo(clips);
        clips.Width=CardWidth-28;
        clips.SelectedIndexChanged+=(_,_)=>{
            string id=(clips.SelectedItem as Choice)?.Item.Id;
            foreach(Control c in lanes.Controls)
                if(c is TrackRow row && row.SelectedClip!=id) { row.SelectedClip=id; row.Invalidate(); }
        };
        tools.Controls.Add(clips);
        tools.Controls.Add(new Caption("再生位置（白い線）を基準に編集します。",CardWidth-28));
        split=ButtonFor(tools,"位置で分割",()=>Edit("split"));
        trim=ButtonFor(tools,"左をトリム",()=>Edit("trim"));
        move=ButtonFor(tools,"位置に移動",()=>Edit("move"));
        undo=ButtonFor(tools,"元に戻す",()=>Edit("undo"));
        redo=ButtonFor(tools,"やり直す",()=>Edit("redo"));
        AddCard(card);
        SetupMidi();
    }
    partial void DecorateRow(TrackRow row) {
        var regions=(mix.Plan ?? model.Compile()).Regions.Where(r=>r.Track==row.Index).ToArray();
        row.ClipStarts=regions.Select(r=>r.Clip.Start).ToArray();
        row.ClipEnds=regions.Select(r=>r.Clip.End).ToArray();
        row.ClipIds=regions.Select(r=>r.Clip.Id).ToArray();
        row.SelectedClip=(clips.SelectedItem as Choice)?.Item.Id;
    }
    // Clicking inside a clip on a lane also picks it for the clip tools.
    partial void LaneClicked(TrackRow row,int target) {
        for(int i=0;i<row.ClipIds.Length;i++) {
            if(target<row.ClipStarts[i] || target>=row.ClipEnds[i]) continue;
            foreach(Choice item in clips.Items)
                if(item.Item.Id==row.ClipIds[i]) { clips.SelectedItem=item; return; }
        }
    }
    partial void Snap() {
        if(clips.Items.Count==0) return;
        clips.SelectedIndex=0;
        Jump(3*48000);
        Edit("split");
        var data=model.Midi.AddTrack("MIDI 1").AddClip(1,0,BarTicks*4);
        for(int i=0;i<8;i++) data=data.AddNote(1,i*BarTicks/2,BarTicks/4,69,80);
        ChangeMidi(data,1,1);
    }
    void RequirePlain() {
        if(Locked) throw new InvalidOperationException("停止してから編集してください");
        if(Arranged) throw new InvalidOperationException("配置のあるプロジェクトでは素材を追加・削除できません。");
    }
    void RebuildModel() {
        var previous=model;
        model=new ProjectModel(mix,previous?.Tempo);
        if(previous!=null) model.CopyMidiFrom(previous);
        mix.Plan=model.PlanForMix();
    }
    void RefreshChoices() {
        if(model==null) RebuildModel();
        RefreshMidi();
        string current=(clips.SelectedItem as Choice)?.Item.Id;
        clips.Items.Clear();
        foreach(var c in model.Audio.Clips.OrderBy(x=>x.TrackId).ThenBy(x=>x.Start))
            clips.Items.Add(new Choice(c));
        if(clips.Items.Count!=0) {
            clips.SelectedItem=clips.Items.OfType<Choice>().FirstOrDefault(c=>c.Item.Id==current)
                ?? clips.Items[0];
        }
    }
    internal void Edit(string command) {
        if(Locked) return;
        if(command is "undo" or "redo") { RestoreEdit(command=="undo"); return; }
        if(clips.SelectedItem is not Choice choice) return;
        var c=choice.Item;
        var timeline=model.Audio;
        string selected=c.Id;
        switch(command) {
            case "split":
                if(frame<=c.Start || frame>=c.End || clips.Items.Count>=128)
                    throw new InvalidOperationException("選択クリップの内側を指定してください。最大128クリップです。");
                selected=Guid.NewGuid().ToString("N");
                timeline.Split(c.Id,frame,selected);
                break;
            case "trim":
                if(frame<=c.Start || frame>=c.End)
                    throw new InvalidOperationException("左端を移す位置をクリップの内側に指定してください。");
                timeline.Trim(c.Id,frame,c.End);
                break;
            case "move":
                if(frame+c.Length>UiLimit) throw new InvalidOperationException("実証版の時間上限を超えます。");
                if(frame==c.Start) return;
                timeline.Move(c.Id,c.TrackId,frame);
                break;
            default: throw new ArgumentException(nameof(command));
        }
        mix.Plan=model.PlanForMix();
        CommitEdit();
        RefreshTracks();
        foreach(Choice item in clips.Items)
            if(item.Item.Id==selected) { clips.SelectedItem=item; break; }
    }
    void Peaks(Track track,int length,int[] peaks) {
        int index=mix.IndexOf(track);
        foreach(var r in (mix.Plan ?? model.Compile()).Regions) {
            if(r.Track!=index) continue;
            var c=r.Clip;
            for(long f=c.Start;f<c.End;f++) {
                int x=(int)(f*peaks.Length/length);
                for(int ch=0;ch<r.Source.Channels;ch++) {
                    double value=Math.Abs((double)r.Source.Sample(c.Offset+f-c.Start,ch))*c.GainAt(f);
                    peaks[x]=Math.Max(peaks[x],(int)Math.Min(value,32768));
                }
            }
        }
    }
}
