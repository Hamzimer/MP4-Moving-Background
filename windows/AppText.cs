using System;
using System.Globalization;

internal static class AppText
{
    internal static string Translate(string language, string english)
    {
        if (language == "system") language = CultureInfo.CurrentUICulture.Name;
        bool japanese = language.StartsWith("ja", StringComparison.OrdinalIgnoreCase);
        bool chinese = language.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase) ||
            language == "zh-TW" || language == "zh-HK" || language == "zh-MO";
        if (!japanese && !chinese) return english;
        switch (english)
        {
            case "Video Wallpaper": return japanese ? "動画壁紙" : "動態桌布";
            case "Open Settings…": return japanese ? "設定を開く…" : "開啟設定⋯";
            case "Play": return japanese ? "再生" : "播放";
            case "Stop": return japanese ? "停止" : "停止";
            case "Hide to tray": return japanese ? "通知領域に格納" : "隱藏至通知區域";
            case "Quit": return japanese ? "終了" : "結束";
            case "Display {0}": return japanese ? "ディスプレイ {0}" : "顯示器 {0}";
            case "Loading video": return japanese ? "動画を読み込み中" : "正在載入影片";
            case "No video available on the connected displays": return japanese ? "接続中のディスプレイに再生できる動画がありません" : "已連接的顯示器沒有可播放的影片";
            case "Primary": return japanese ? "メイン" : "主要";
            case "No video selected": return japanese ? "動画未選択" : "尚未選取影片";
            case "Stopped": return japanese ? "停止中" : "已停止";
            case "Playing wallpaper": return japanese ? "壁紙を再生中" : "正在播放桌布";
            case "Waiting for the desktop": return japanese ? "デスクトップを待機中" : "正在等待桌面";
            case "Paused while Windows is locked": return japanese ? "画面ロック中のため一時停止中" : "鎖定畫面時已暫停";
            case "Paused while the desktop is hidden": return japanese ? "デスクトップが隠れているため一時停止中" : "桌面隱藏時已暫停";
            case "Cannot play the video.": return japanese ? "動画を再生できません。" : "無法播放影片。";
            case "Retry": return japanese ? "再試行" : "重試";
            case "Playback timed out.": return japanese ? "再生が応答しないため停止しました。" : "播放無回應，已停止。";
            case "Playback stopped unexpectedly.": return japanese ? "再生が予期せず停止しました。" : "播放意外停止。";
            case "Windows Explorer desktop was not found.": return japanese ? "エクスプローラーのデスクトップが見つかりません。" : "找不到檔案總管的桌面。";
            case "Windows Explorer did not provide a wallpaper layer.": return japanese ? "エクスプローラーの壁紙用レイヤーが見つかりません。" : "找不到檔案總管的桌布圖層。";
            case "Cannot create the wallpaper window.": return japanese ? "壁紙の描画ウィンドウを作成できません。" : "無法建立桌布播放視窗。";
            case "Windows Explorer disconnected the wallpaper.": return japanese ? "エクスプローラーと壁紙の接続が切れました。" : "檔案總管已中斷桌布連線。";
            case "Playback could not start.": return japanese ? "再生を開始できませんでした。" : "無法開始播放。";
            case "Low CPU (360p / 12 fps)": return japanese ? "低CPUモード（360p / 12 fps）" : "低 CPU 模式（360p / 12 fps）";
            case "The first conversion may briefly increase CPU usage.": return japanese ? "初回の変換中は一時的にCPU使用率が上がります。" : "首次轉檔時，CPU 使用率可能暫時上升。";
            case "Preparing low-CPU video": return japanese ? "低負荷用の動画を準備中" : "正在準備低負載影片";
            case "Restoring wallpaper": return japanese ? "壁紙を復旧中" : "正在恢復桌布";
            case "Clear": return japanese ? "解除" : "清除";
            case "Choose…": return japanese ? "選択…" : "選擇⋯";
            case "Change…": return japanese ? "変更…" : "變更⋯";
            case "Resume wallpaper on launch": return japanese ? "起動時に前回の壁紙を再生" : "啟動時播放上次的桌布";
            case "Language": return japanese ? "表示言語" : "顯示語言";
            case "System default": return japanese ? "システム設定に従う" : "跟隨系統設定";
            case "MP4 video (*.mp4)|*.mp4": return japanese ? "MP4動画 (*.mp4)|*.mp4" : "MP4 影片 (*.mp4)|*.mp4";
            default: return english;
        }
    }
}
