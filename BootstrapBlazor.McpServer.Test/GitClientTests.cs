// BootstrapBlazor.McpServer.Test/GitClientTests.cs
using BootstrapBlazor.McpServer.Services;
using LibGit2Sharp;

public class GitClientTests
{
    [Fact]
    public void Clone_RefExists_Checkout_WorksOffline()
    {
        var root = Path.Combine(Path.GetTempPath(), "git-t-" + Guid.NewGuid().ToString("N"));
        try
        {
            // LibGit2Sharp 0.31 在 bare 仓库上 Commit 抛 BareRepositoryException（Index 不可用），
            // 按 brief 弹性点改为非 bare 源仓库：写文件 + Stage + Commit + 打 tag，断言项不变
            var src = Path.Combine(root, "src"); var work = Path.Combine(root, "work");
            Repository.Init(src);
            File.WriteAllText(Path.Combine(src, "a.txt"), "hello");
            using (var repo = new Repository(src))
            {
                Commands.Stage(repo, "a.txt");
                repo.Commit("init", new Signature("t", "t", DateTimeOffset.Now), new Signature("t", "t", DateTimeOffset.Now));
                repo.ApplyTag("v10.8.1");
            }

            var git = new GitClient();
            Assert.False(git.IsValid(work));
            git.Clone(src, work);
            Assert.True(git.IsValid(work));
            Assert.True(git.RefExists(work, "v10.8.1"));
            Assert.False(git.RefExists(work, "v9.9.9"));
            git.Checkout(work, "v10.8.1", force: true);
            Assert.Equal(7, git.HeadCommit(work).Length);

            // brief 弹性点附带的 Fetch 验证：源仓库追加 v10.8.2 后 Fetch 应拉到新 tag（本地路径 origin，无网络）
            using (var repo = new Repository(src))
            {
                File.AppendAllText(Path.Combine(src, "a.txt"), " world");
                Commands.Stage(repo, "a.txt");
                repo.Commit("second", new Signature("t", "t", DateTimeOffset.Now), new Signature("t", "t", DateTimeOffset.Now));
                repo.ApplyTag("v10.8.2");
            }
            git.Fetch(work);
            Assert.True(git.RefExists(work, "v10.8.2"));
        }
        finally
        {
            // 测试自有脚手架：git 将 loose object 写为只读文件，须先去掉只读属性才能删除目录（best-effort，断言不受影响）
            try
            {
                foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                    File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(root, true);
            }
            catch { /* best-effort */ }
        }
    }
}
