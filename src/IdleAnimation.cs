using System;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace DesktopKitten {
    public sealed class IdleHabit {
        public string Name;
        public string Folder;
        public int Frames;
    }

    public sealed class IdleStartup {
        public string Folder;
        public int Frames, Width, Height, OriginX, OriginY, FrameDurationMs;
        public int DurationMs { get { return Frames * FrameDurationMs; } }
        public WorkAnimation Layout { get; private set; }
        public void Validate(string root) {
            if (string.IsNullOrWhiteSpace(Folder) || Folder.Contains("..") || Path.IsPathRooted(Folder) ||
                Folder.IndexOf('/') >= 0 || Folder.IndexOf('\\') >= 0 ||
                Width < 192 || Width > 512 || Height < 208 || Height > 512 ||
                OriginX > 0 || OriginX < -160 || OriginY > 0 || OriginY < -160 ||
                FrameDurationMs < 20 || FrameDurationMs > 1000 || Frames < 1 || Frames > 256)
                throw new InvalidDataException("启动动画配置无效");
            for (int i = 0; i < Frames; i++) {
                string p = Path.Combine(root, Folder, "frame-" + i.ToString("000") + ".png");
                if (!File.Exists(p)) throw new InvalidDataException("缺少启动帧素材：" + Folder + "/frame-" + i.ToString("000") + ".png");
            }
            Layout = new WorkAnimation { Width = Width, Height = Height, OriginX = OriginX, OriginY = OriginY };
        }
    }

    public sealed class IdlePose {
        public string Folder;
        public int FrameIndex;
        public int BlinkPhase;
        public bool IsHabit;
        public string Key { get { return "idle-v2:" + Folder + ":" + FrameIndex + ":" + BlinkPhase; } }
    }

    public sealed class IdleAnimation {
        public int SchemaVersion, Width, Height, OriginX, OriginY, FrameDurationMs, CalmFrames;
        public string CalmFolder;
        public string[] BlinkFiles;
        public IdleStartup Startup;
        public IdleHabit[] Habits;
        public WorkAnimation Layout { get; private set; }

        public static IdleAnimation Load(string path) {
            if (!File.Exists(path)) return null;
            if (new FileInfo(path).Length > 64 * 1024) throw new InvalidDataException("待机动画配置过大");
            var value = new JavaScriptSerializer().Deserialize<IdleAnimation>(File.ReadAllText(path));
            if (value == null) throw new InvalidDataException("待机动画配置为空");
            value.Validate();
            string root = Path.GetDirectoryName(path);
            for (int i = 0; i < value.CalmFrames; i++) EnsureExists(root, value.CalmFolder, i);
            foreach (var blink in value.BlinkFiles) {
                if (!File.Exists(Path.Combine(root, blink.Replace('/', Path.DirectorySeparatorChar))))
                    throw new InvalidDataException("缺少眨眼素材：" + blink);
            }
            if (value.Startup != null) value.Startup.Validate(root);
            foreach (var h in value.Habits) {
                for (int i = 0; i < h.Frames; i++) EnsureExists(root, h.Folder, i);
            }
            return value;
        }

        public void Validate() {
            if (SchemaVersion != 1 || Width < 192 || Width > 512 || Height < 208 || Height > 512 ||
                OriginX > 0 || OriginX < -128 || OriginY > 0 || OriginY < -128 ||
                FrameDurationMs < 20 || FrameDurationMs > 1000 || CalmFrames < 1 || CalmFrames > 256)
                throw new InvalidDataException("待机动画尺寸或帧率配置无效");
            CheckSafeFolder(CalmFolder);
            if (BlinkFiles == null || BlinkFiles.Length == 0 || BlinkFiles.Length > 8)
                throw new InvalidDataException("眨眼素材配置无效");
            foreach (var blink in BlinkFiles) CheckSafeFile(blink);
            if (Habits == null || Habits.Length > 16) throw new InvalidDataException("习惯动作配置无效");
            foreach (var h in Habits) {
                if (h == null || string.IsNullOrWhiteSpace(h.Name) || h.Frames < 1 || h.Frames > 256)
                    throw new InvalidDataException("习惯动作参数无效");
                CheckSafeFolder(h.Folder);
            }
            Layout = new WorkAnimation { Width = Width, Height = Height, OriginX = OriginX, OriginY = OriginY };
        }

        static void EnsureExists(string root, string folder, int index) {
            string path = Path.Combine(root, folder, "frame-" + index.ToString("000") + ".png");
            if (!File.Exists(path)) throw new InvalidDataException("缺少待机帧素材：" + folder + "/frame-" + index.ToString("000") + ".png");
        }

        static void CheckSafeFolder(string folder) {
            if (string.IsNullOrWhiteSpace(folder) || folder.Contains("..") || Path.IsPathRooted(folder) ||
                folder.IndexOf('/') >= 0 || folder.IndexOf('\\') >= 0)
                throw new InvalidDataException("待机动画目录名称无效：" + folder);
        }

        static void CheckSafeFile(string file) {
            if (string.IsNullOrWhiteSpace(file) || file.Contains("..") || Path.IsPathRooted(file))
                throw new InvalidDataException("待机动画文件路径无效：" + file);
        }
    }

    public sealed class IdleScheduler {
        readonly IdleAnimation animation;
        readonly Func<int> nextDelayMs;
        readonly Func<int, int> nextHabitPick;
        double calmOrigin, blinkOrigin, habitStart, habitNextAt;
        int habitIndex = -1, lastHabit = -1;

        public IdleScheduler(IdleAnimation animation, Func<int> nextDelayMs = null, Func<int, int> nextHabitPick = null) {
            if (animation == null) throw new ArgumentNullException("animation");
            this.animation = animation;
            var rng = new Random();
            this.nextDelayMs = nextDelayMs ?? (() => rng.Next(18000, 40001));
            this.nextHabitPick = nextHabitPick ?? (count => rng.Next(count));
            Reset(0);
        }

        public void Reset(double now) {
            calmOrigin = now;
            blinkOrigin = now;
            habitIndex = -1;
            habitStart = now;
            habitNextAt = now + Math.Max(1000, nextDelayMs());
        }

        public static int BlinkPhase(double ms) {
            double t = ((ms % 5000.0) + 5000.0) % 5000.0;
            return t < 4200 ? 0 : t < 4265 ? 1 : t < 4350 ? 2 : t < 4425 ? 3 : 0;
        }

        public IdlePose Sample(double now, bool animated) {
            if (!animated || double.IsNaN(now)) {
                return new IdlePose { Folder = animation.CalmFolder, FrameIndex = 0, BlinkPhase = 0, IsHabit = false };
            }
            if (habitIndex < 0 && animation.Habits.Length > 0 && now >= habitNextAt) {
                habitIndex = PickHabit();
                lastHabit = habitIndex;
                habitStart = now;
            }
            if (habitIndex >= 0) {
                var habit = animation.Habits[habitIndex];
                double habitElapsed = Math.Max(0, now - habitStart);
                double habitTotal = habit.Frames * (double)animation.FrameDurationMs;
                if (habitElapsed < habitTotal) {
                    int idx = Math.Min(habit.Frames - 1, (int)Math.Floor(habitElapsed / animation.FrameDurationMs));
                    return new IdlePose { Folder = habit.Folder, FrameIndex = idx, BlinkPhase = 0, IsHabit = true };
                }
                habitIndex = -1;
                calmOrigin = now;
                blinkOrigin = now;
                habitNextAt = now + Math.Max(1000, nextDelayMs());
            }
            double calmTotal = animation.CalmFrames * (double)animation.FrameDurationMs;
            double calmElapsed = ((Math.Max(0, now - calmOrigin) % calmTotal) + calmTotal) % calmTotal;
            int calmIdx = Math.Min(animation.CalmFrames - 1, (int)Math.Floor(calmElapsed / animation.FrameDurationMs));
            int blink = BlinkPhase(Math.Max(0, now - blinkOrigin));
            return new IdlePose { Folder = animation.CalmFolder, FrameIndex = calmIdx, BlinkPhase = blink, IsHabit = false };
        }

        int PickHabit() {
            int count = animation.Habits.Length;
            if (count <= 1 || lastHabit < 0) return ((nextHabitPick(count) % count) + count) % count;
            int choice = ((nextHabitPick(count - 1) % (count - 1)) + (count - 1)) % (count - 1);
            return choice >= lastHabit ? choice + 1 : choice;
        }
    }
}
