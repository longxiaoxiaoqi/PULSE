using System;
using System.Linq;
using System.Windows.Forms;

namespace Noun
{
    internal sealed class CuePicker
    {
        internal const string RandomMode = "Random", Off = "Off";
        internal static readonly CueKind[] Order = {
            CueKind.Drop, CueKind.Tired, CueKind.Fish, CueKind.Sleep, CueKind.Overload,
            CueKind.Ghost, CueKind.Hourglass, CueKind.Hammer, CueKind.Squeeze, CueKind.Heartbeat
        };
        static readonly CueKind[][] groups = {
            new[] { CueKind.Drop, CueKind.Sleep, CueKind.Hourglass },
            new[] { CueKind.Tired, CueKind.Squeeze, CueKind.Heartbeat },
            new[] { CueKind.Fish, CueKind.Overload, CueKind.Hammer },
            new[] { CueKind.Ghost }
        };
        readonly Random random;
        CueKind? last;
        internal CuePicker(Random source = null) { random = source ?? new Random(); }
        internal static string Mode(string value) =>
            value == Off || Order.Any(k => k.ToString() == value) ? value : RandomMode;

        internal static int Group(int ticket) => ticket < 50 ? 0 : ticket < 80 ? 1 : ticket < 97 ? 2 : 3;

        internal CueKind Pick(string mode)
        {
            if (Mode(mode) != RandomMode && mode != Off)
                last = (CueKind)Enum.Parse(typeof(CueKind), mode);
            else
            {
                // The ghost is a singleton. After it plays, redistribute its tickets proportionally.
                var pool = groups[Group(random.Next(last == CueKind.Ghost ? 97 : 100))];
                var choices = pool.Where(k => k != last).ToArray();
                last = choices[random.Next(choices.Length)];
            }
            return last.Value;
        }
    }

    internal static class CueMenu
    {
        static readonly string[] zh = { "最后一滴", "累瘫了", "小鱼搁浅", "原地睡觉", "系统过载",
            "小幽灵离职", "沙漏接管", "捶打额度", "偷偷挤一挤", "心跳停止" };
        static readonly string[] en = { "Last drop", "Worn out", "Stranded fish", "Nap time", "Overload",
            "Ghost farewell", "Hourglass", "Hammer time", "One last squeeze", "Flatline" };
        internal static string Label(int i, bool english) => (i+1).ToString("00") + "   " + (english ? en : zh)[i];

        internal static ToolStripMenuItem Create(Preferences p, Action<string> choose, Action<CueKind?> preview, Func<bool> visible)
        {
            var root = new ToolStripMenuItem(p.T("彩蛋动画", "Quota animations")) { Name = "Cues" };
            var random = new ToolStripMenuItem(p.T("随机播放", "Random")) { Name = "Random" };
            var fixedMode = new ToolStripMenuItem(p.T("指定动画", "Choose animation")) { Name = "Fixed" };
            var tryIt = new ToolStripMenuItem(p.T("预览动画", "Preview")) { Name = "Preview" };
            var off = new ToolStripMenuItem(p.T("关闭彩蛋", "Off")) { Name = "Off" };
            void Refresh()
            {
                string mode = CuePicker.Mode(p.AnimationMode());
                random.Checked = mode == CuePicker.RandomMode;
                off.Checked = mode == CuePicker.Off;
                fixedMode.Checked = !off.Checked && !random.Checked;
                foreach (ToolStripMenuItem item in fixedMode.DropDownItems)
                    item.Checked = item.Name == mode;
                tryIt.Enabled = visible() && p.Style == 0;
                tryIt.Text = !visible() ? p.T("请先显示组件", "Show widget first") :
                    p.Style != 0 ? p.T("仅贴顶模式可预览", "Docked preview only") : p.T("预览动画", "Preview");
            }
            void SelectMode(string mode) { choose(mode); Refresh(); }
            random.Click += (s,e) => SelectMode(CuePicker.RandomMode);
            off.Click += (s,e) => SelectMode(CuePicker.Off);
            tryIt.DropDownItems.Add(p.T("随机预览", "Surprise me"),null,(s,e) => preview(null)).Name = "Random";
            tryIt.DropDownItems.Add(new ToolStripSeparator());
            for (int i=0; i<CuePicker.Order.Length; i++)
            {
                var kind = CuePicker.Order[i];
                string title = Label(i,p.English);
                fixedMode.DropDownItems.Add(title,null,(s,e) => SelectMode(kind.ToString())).Name = kind.ToString();
                tryIt.DropDownItems.Add(title,null,(s,e) => preview(kind)).Name = kind.ToString();
            }
            root.DropDownItems.AddRange(new ToolStripItem[] { random, fixedMode, new ToolStripSeparator(), tryIt, new ToolStripSeparator(), off });
            root.DropDownOpening += (s,e) => Refresh();
            Refresh();
            return root;
        }
    }
}
