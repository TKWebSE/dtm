using System;
using System.IO;
using System.Windows.Forms;
using System.Drawing;
using Dtm.MidiDomain;

sealed partial class Studio {
    readonly ComboBox score=new(){Width=CardWidth-28,DropDownStyle=ComboBoxStyle.DropDownList};
    internal Func<string> PickMidiPath;

    void SetupMidi() {
        var card=new Card("MIDI");
        var strip=card.Body;
        Styled.Combo(score);
        midiImport=ButtonFor(strip,"MIDI 読込",ImportMidi);
        midiClear=ButtonFor(strip,"MIDI 削除",()=>{
            if(Locked || model.Midi.Tracks.IsEmpty) return;
            if(MessageBox.Show(this,"MIDI トラック、クリップ、ノートをすべて削除しますか？ 元に戻す操作が可能です。",Theme.AppName,
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                SetMidi(model.Tempo,Array.Empty<Note>(),model.Meter,model.SkippedMetaEvents);
        });
        strip.Controls.Add(score);
        strip.Controls.Add(new Caption("内蔵の正弦波で発音  ·  同時に最大64音",CardWidth-28));
        AddCard(card);
    }

    void ImportMidi() {
        if(Locked) return;
        using var picker=new OpenFileDialog{Filter="SMF 0 (PPQ)|*.mid;*.midi"};
        string path;
        if(PickMidiPath!=null) path=PickMidiPath();
        else {
            if(picker.ShowDialog(this)!=DialogResult.OK) return;
            path=picker.FileName;
        }
        if(path==null) return;
        using var stream=File.OpenRead(path);
        if(stream.Length>SmfReader.MaxBytes) throw new InvalidDataException("MIDI ファイルは16 MiBまでです。");
        var bytes=new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        var smf=SmfReader.Read(bytes);
        var notes=smf.GetNotes();
        if(notes.Length==0) throw new InvalidDataException("ノートがありません。");
        if(!model.Midi.Tracks.IsEmpty && MessageBox.Show(this,"現在のMIDIトラック、クリップ、ノートとテンポを置換しますか？ 元に戻す操作が可能です。",
            Theme.AppName,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        SetMidi(smf.Tempo,notes,smf.Meter,smf.SkippedMetaEvents);
    }

    internal void SetMidi(TempoMap tempo,Note[] notes,Meter meter=null,int skipped=0) {
        if(Locked) return;
        model.ReplaceMidi(tempo,notes,meter,skipped);
        mix.Plan=model.PlanForMix();
        CommitEdit();
        selectedTrack=selectedClip=0;
        frame=0;
        RefreshTracks();
    }

    void RefreshMidi() {
        var points=model.Tempo.GetPoints();
        score.BeginUpdate();
        try {
            score.Items.Clear();
            score.Items.Add($"{model.Meter.Numerator}/{model.Meter.Denominator}  |  メタ {model.SkippedMetaEvents} 件除外  |  {model.Notes.Count} 音  |  PPQ {model.Tempo.Ppq}");
            score.Items.Add($"MIDI {model.Midi.Tracks.Length} 本  |  テンポ {points.Length} 件  |  除外したメタ情報の内容は保存されません");
            for(int i=0;i<Math.Min(128,points.Length);i++)
                score.Items.Add($"Tick {points[i].Tick}   {60000000.0/points[i].MicrosecondsPerQuarter:F2} BPM");
            for(int i=0;i<Math.Min(512,model.Notes.Count);i++) {
                var n=model.Notes[i];
                score.Items.Add($"Tick {n.StartTick}–{n.EndTick}   Ch {n.Channel+1}   音高 {n.Pitch}   強さ {n.Velocity}");
            }
            if(points.Length>128 || model.Notes.Count>512) score.Items.Add("表示はテンポ128件・ノート512件まで");
            score.SelectedIndex=0;
        } finally { score.EndUpdate(); }
    }
}
