using System.IO;
using System.Windows;

namespace ChatMenu;

public partial class App : Application
{
    private Mutex? _single;

    private void OnStartup(object sender, StartupEventArgs e)
    {
        // --list prints what the menu would show, for checks without a window.
        if (e.Args is ["--list", var output])
        {
            var store = new Store();
            var chats = ChatSource.Personal(new ChatSource().Load(), store.Value);
            File.WriteAllLines(output, chats.Select(c => $"{c.Id}\t{c.Status}\t{c.IsMain}\t{c.Project}\t{c.Title}"));
            Shutdown();
            return;
        }

        // --with-claude opens the menu if it is missing, and quits by itself.
        if (e.Args is ["--with-claude"])
        {
            try { Launch.WithClaude(); }
            catch (Exception error) { Store.Log(error); }
            Shutdown();
            return;
        }

        _single = new Mutex(true, Launch.Mutex, out var isFirst);
        if (!isFirst)
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, error) =>
        {
            Store.Log(error.Exception);
            error.Handled = true;
        };
        new MainWindow().Show();
    }
}
