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
            case "Default video": return japanese ? "共通の動画" : "共用影片";
            case "Default wallpaper": return japanese ? "既定の壁紙" : "預設桌布";
            case "Display settings": return japanese ? "ディスプレイ別の設定" : "各顯示器設定";
            case "Primary": return japanese ? "メイン" : "主要";
            case "No video selected": return japanese ? "動画未選択" : "尚未選取影片";
            case "Stopped": return japanese ? "停止中" : "已停止";
            case "Playing wallpaper": return japanese ? "壁紙を再生中" : "正在播放桌布";
            case "Waiting for the desktop": return japanese ? "デスクトップを待機中" : "正在等待桌面";
            case "Paused while Windows is locked": return japanese ? "画面ロック中のため一時停止中" : "鎖定畫面時已暫停";
            case "Paused while the desktop is hidden": return japanese ? "デスクトップが隠れているため一時停止中" : "桌面隱藏時已暫停";
            case "Cannot play the video.": return japanese ? "動画を再生できません。" : "無法播放影片。";
            case "Clear": return japanese ? "解除" : "清除";
            case "Use default": return japanese ? "共通に戻す" : "恢復共用設定";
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
