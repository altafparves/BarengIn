using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using BarengIn.Desktop.Logic;

namespace BarengIn.Desktop.Views;

/// <summary>Trip chat between the driver and accepted riders. Checks for new messages every few seconds.</summary>
public partial class ChatWindow : Window
{
    private readonly DispatcherTimer poll;
    private int shownCount = -1;

    public ChatWindow()
        : this(0, "Trip chat", "")
    {
    }

    public ChatWindow(int rideId, string title, string subtitle)
    {
        InitializeComponent();
        RideId = rideId;
        lblChatTitle.Text = title;
        lblChatSubtitle.Text = subtitle;
        lblChatInitials.Text = Display.Initials(title);
        lblEmptyHint.Text = "Say hi, share where exactly you'll wait, or let them know if you're running late.";
        Refresh();

        poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        poll.Tick += (_, _) => Refresh();
        if (AppDb.IsAvailable)
        {
            poll.Start();
        }

        Closed += (_, _) => poll.Stop();
    }

    public int RideId { get; }

    /// <summary>The messages currently on screen.</summary>
    public IReadOnlyList<ChatBubble> Messages { get; private set; } = Array.Empty<ChatBubble>();

    public void Refresh()
    {
        try
        {
            Messages = ChatLogic.Load(RideId);
        }
        catch
        {
            // Keep the last messages if the database hiccups.
            return;
        }

        pnlEmpty.IsVisible = Messages.Count == 0;
        if (Messages.Count != shownCount)
        {
            lvMessages.ItemsSource = Messages;
            shownCount = Messages.Count;
            Dispatcher.UIThread.Post(() => svMessages.ScrollToEnd(), DispatcherPriority.Background);
        }
    }

    /// <summary>Sends what is in the message box. Returns false when nothing was sent.</summary>
    public bool SendCurrent()
    {
        bool sent;
        try
        {
            sent = ChatLogic.Send(RideId, tbMessage.Text ?? "");
        }
        catch
        {
            sent = false;
        }

        if (sent)
        {
            tbMessage.Text = "";
            Refresh();
        }

        return sent;
    }

    private void btnSend_Click(object? sender, RoutedEventArgs e) => SendCurrent();

    private void tbMessage_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SendCurrent();
            e.Handled = true;
        }
    }

    private void btnBack_Click(object? sender, RoutedEventArgs e) => Close();
}
