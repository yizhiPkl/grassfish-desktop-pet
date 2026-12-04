using System;
using System.IO;
using System.Web.Script.Serialization;

namespace DesktopKitten {
    public sealed class WalkDirection {
        public string EntryFolder, LoopFolder, ExitFolder;
        public int EntryFrames, LoopFrames, ExitFrames;
    }

    public sealed class WalkPose {
        public string Direction, Phase, Folder;
        public int FrameIndex;
        public string Key { get { return "walk:" + Folder + ":" + FrameIndex; } }
    }

    public sealed class WalkAnimation {
        public int SchemaVersion, Width, Height, OriginX, OriginY, TransitionDurationMs, LoopDurationMs;
        public WalkDirection Right, Left;
        public WorkAnimation Layout { get; private set; }

        public WalkDirection Track(string direction) {
            return direction == "left" ? Left : Right;
        }

        public static WalkAnimation Load(string path) {
            if (!File.Exists(path)) return null;
            if (new FileInfo(path).Length > 64 * 1024) throw new InvalidDataException("行走动画配置过大");
            var value = new JavaScriptSerializer().Deserialize<WalkAnimation>(File.ReadAllText(path));
            if (value == null) throw new InvalidDataException("行走动画配置为空");
            value.Validate();
            string root = Path.GetDirectoryName(path);
            EnsureTrack(root, value.Right);
            EnsureTrack(root, value.Left);
            return value;
        }

        public void Validate() {
            if (SchemaVersion != 1 || Width < 192 || Width > 512 || Height < 208 || Height > 512 ||
                OriginX > 0 || OriginX < -160 || OriginY > 0 || OriginY < -160 ||
                TransitionDurationMs < 20 || TransitionDurationMs > 1000 ||
                LoopDurationMs < 20 || LoopDurationMs > 1000 || Right == null || Left == null)
                throw new InvalidDataException("行走动画尺寸或帧率配置无效");
            CheckDirection(Right, "右走");
            CheckDirection(Left, "左走");
            Layout = new WorkAnimation { Width = Width, Height = Height, OriginX = OriginX, OriginY = OriginY };
        }

        static void CheckDirection(WalkDirection d, string label) {
            CheckSafeFolder(d.EntryFolder); CheckSafeFolder(d.LoopFolder); CheckSafeFolder(d.ExitFolder);
            if (d.EntryFrames < 1 || d.EntryFrames > 128 || d.LoopFrames < 1 || d.LoopFrames > 128 || d.ExitFrames < 1 || d.ExitFrames > 128)
                throw new InvalidDataException(label + "帧数配置无效");
        }

        static void EnsureTrack(string root, WalkDirection d) {
            for (int i = 0; i < d.EntryFrames; i++) EnsureFrame(root, d.EntryFolder, i);
            for (int i = 0; i < d.LoopFrames; i++) EnsureFrame(root, d.LoopFolder, i);
            for (int i = 0; i < d.ExitFrames; i++) EnsureFrame(root, d.ExitFolder, i);
        }

        static void EnsureFrame(string root, string folder, int i) {
            string p = Path.Combine(root, folder, "frame-" + i.ToString("000") + ".png");
            if (!File.Exists(p)) throw new InvalidDataException("缺少行走帧素材：" + folder + "/frame-" + i.ToString("000") + ".png");
        }

        static void CheckSafeFolder(string folder) {
            if (string.IsNullOrWhiteSpace(folder) || folder.Contains("..") || Path.IsPathRooted(folder) ||
                folder.IndexOf('/') >= 0 || folder.IndexOf('\\') >= 0)
                throw new InvalidDataException("行走动画目录无效：" + folder);
        }
    }

    public sealed class WalkPlayer {
        readonly WalkAnimation animation;
        string direction = "right", phase = "idle";
        double phaseStart;

        public bool Active { get { return phase != "idle"; } }
        public bool Returning { get { return phase == "exit"; } }

        public WalkPlayer(WalkAnimation animation) {
            if (animation == null) throw new ArgumentNullException("animation");
            this.animation = animation;
        }

        public void Cancel() { phase = "idle"; }

        public void BeginWalk(string nextDirection, double now) {
            string norm = nextDirection == "left" ? "left" : "right";
            if (phase == "entry" || phase == "loop") {
                if (norm == direction) return;
                direction = norm;
                if (phase == "entry") phaseStart = now;
                return;
            }
            direction = norm;
            phase = "entry";
            phaseStart = now;
        }

        public bool BeginExit(double now, bool animated) {
            if (!animated || (phase != "entry" && phase != "loop")) {
                Cancel();
                return false;
            }
            phase = "exit";
            phaseStart = now;
            return true;
        }

        public WalkPose Sample(double now, bool animated) {
            if (phase == "idle") return null;
            var track = animation.Track(direction);
            if (!animated || double.IsNaN(now)) {
                if (phase == "exit") { Cancel(); return null; }
                return new WalkPose { Direction = direction, Phase = "loop", Folder = track.LoopFolder, FrameIndex = 0 };
            }
            double elapsed = Math.Max(0, now - phaseStart);
            if (phase == "entry") {
                double entryTotal = track.EntryFrames * (double)animation.TransitionDurationMs;
                if (elapsed < entryTotal) {
                    int idx = Math.Min(track.EntryFrames - 1, (int)Math.Floor(elapsed / animation.TransitionDurationMs));
                    return new WalkPose { Direction = direction, Phase = "entry", Folder = track.EntryFolder, FrameIndex = idx };
                }
                phase = "loop";
                phaseStart = phaseStart + entryTotal;
                elapsed = Math.Max(0, now - phaseStart);
            }
            if (phase == "loop") {
                double loopTotal = track.LoopFrames * (double)animation.LoopDurationMs;
                double t = ((elapsed % loopTotal) + loopTotal) % loopTotal;
                int idx = Math.Min(track.LoopFrames - 1, (int)Math.Floor(t / animation.LoopDurationMs));
                return new WalkPose { Direction = direction, Phase = "loop", Folder = track.LoopFolder, FrameIndex = idx };
            }
            if (phase == "exit") {
                double exitTotal = track.ExitFrames * (double)animation.TransitionDurationMs;
                if (elapsed < exitTotal) {
                    int idx = Math.Min(track.ExitFrames - 1, (int)Math.Floor(elapsed / animation.TransitionDurationMs));
                    return new WalkPose { Direction = direction, Phase = "exit", Folder = track.ExitFolder, FrameIndex = idx };
                }
                Cancel();
                return null;
            }
            return null;
        }
    }
}
