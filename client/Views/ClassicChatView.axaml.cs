using AeroChat.Models;
using AeroChat.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace AeroChat.Views;

public partial class ClassicChatView : UserControl
{
    private MainViewModel? _viewModel;

    private void OnProfileTapped(object? sender, TappedEventArgs e) =>
        (TopLevel.GetTopLevel(this) as MainWindow)?.OnProfileTapped(sender, e);

    public ClassicChatView()
    {
        InitializeComponent();
        AttachmentComposer.Connect(ConversationBody, AttachButton);
        Loaded += ScrollToBottom;
        DataContextChanged += (_, _) =>
        {
            if (_viewModel is not null)
            {
                _viewModel.ScrollToBottomRequested -= ScrollToBottom;
                _viewModel.ScrollToMessageRequested -= ScrollToMessage;
                _viewModel.MessageSearchFocusRequested -= FocusMessageSearch;
            }
            _viewModel = DataContext as MainViewModel;
            if (_viewModel is not null)
            {
                _viewModel.ScrollToBottomRequested += ScrollToBottom;
                _viewModel.ScrollToMessageRequested += ScrollToMessage;
                _viewModel.MessageSearchFocusRequested += FocusMessageSearch;
            }
        };
    }

    private void OnBackToMessages(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
            _viewModel.SelectedChat = null;
    }

    private void ScrollToBottom(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => HistoryScrollViewer.ScrollToEnd(), DispatcherPriority.Background);

    private void FocusMessageSearch(object? sender, EventArgs e)
    {
        if (!IsVisible)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            ClassicMessageSearchBox.Focus();
            ClassicMessageSearchBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void ScrollToMessage(object? sender, Message message)
    {
        if (!IsVisible)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            var index = _viewModel?.SelectedChat?.Messages.IndexOf(message) ?? -1;
            if (index < 0)
                return;

            ClassicMessagesItemsControl.UpdateLayout();
            var container = ClassicMessagesItemsControl.ContainerFromIndex(index);
            container?.BringIntoView();
        }, DispatcherPriority.Background);
    }

    private void OnMessageContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Border { DataContext: Message { IsOutgoing: true, IsCall: false,
                IsEditing: false, IsConfirmingDelete: false, IsSaving: false } message } row)
            return;
        new ContextMenu
        {
            Items =
            {
                new MenuItem { Header = "Edit", Command = message.BeginEditCommand },
                new MenuItem { Header = "Delete", Command = message.BeginDeleteCommand }
            }
        }.Open(row);
        e.Handled = true;
    }
}
