using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RevitIntelligentChat.Core.Updates;
using Xunit;

namespace RevitIntelligentChat.Core.Tests
{
    public sealed class RevitUpdateFilesTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "ric-updates-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }

        private string Update(string id, bool program = true)
        {
            var folder = Path.Combine(_root, id);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "RevitIntelligentChat-0.6.0-R22.msi"), "msi");
            if (program)
                File.WriteAllText(Path.Combine(folder, RevitUpdateFiles.Updater), "exe");
            return folder;
        }

        [Fact]
        public void Only_the_update_that_still_runs_is_kept()
        {
            Update("done");
            Update("broken", program: false);
            var waiting = Update("waiting");
            // Windows does not delete a running program; an open file without FileShare.Delete behaves the same.
            using (File.Open(Path.Combine(waiting, RevitUpdateFiles.Updater), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                RevitUpdateFiles.RemoveFinished(_root);
                Assert.Equal(new[] { "waiting" }, Directory.GetDirectories(_root).Select(Path.GetFileName));
                Assert.Equal(2, Directory.GetFiles(waiting).Length);
            }

            RevitUpdateFiles.RemoveFinished(_root);
            Assert.Empty(Directory.GetDirectories(_root));
        }

        [Fact]
        public void Without_updates_nothing_happens()
        {
            RevitUpdateFiles.RemoveFinished(_root);
            Assert.False(Directory.Exists(_root));
        }

        [Fact]
        public async Task The_cleanup_steps_aside_while_an_update_is_prepared()
        {
            const int year = 1999; // no Revit of this year uses the folder or the mutex
            var folder = Path.Combine(RevitUpdateFiles.Root(year), Guid.NewGuid().ToString("N"));
            using var started = new ManualResetEventSlim();
            using var finish = new ManualResetEventSlim();
            try
            {
                var stage = Task.Run(() => RevitUpdateFiles.Stage(year, () =>
                {
                    Directory.CreateDirectory(folder);
                    started.Set();
                    finish.Wait(TimeSpan.FromSeconds(30));
                }));
                Assert.True(started.Wait(TimeSpan.FromSeconds(30)));
                RevitUpdateFiles.RemoveFinished(year);
                Assert.True(Directory.Exists(folder));

                finish.Set();
                await stage;
                RevitUpdateFiles.RemoveFinished(year);
                Assert.False(Directory.Exists(folder));
            }
            finally
            {
                finish.Set();
                if (Directory.Exists(RevitUpdateFiles.Root(year)))
                    Directory.Delete(RevitUpdateFiles.Root(year), true);
            }
        }
    }
}
