using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;

namespace CWCopilot.Desktop.Localization;

internal static class UiLocalizer
{
    public static string Translate(string value)
    {
        if (value.Contains("safe RX", StringComparison.OrdinalIgnoreCase) &&
            (value.Contains("not confirmed", StringComparison.OrdinalIgnoreCase) ||
             value.Contains("has not confirmed", StringComparison.OrdinalIgnoreCase)))
            return UiText.Get("WorkspaceRadioFaultDetail");
        if (value.Contains("Audio shutdown was not confirmed", StringComparison.OrdinalIgnoreCase))
            return UiText.Get("AudioStopUnconfirmedHelp");
        if (UiText.TryGet(value, out string translated))
        {
            return translated;
        }

        return TryTranslatePattern(value, out translated) ? translated : value;
    }

    private static bool TryTranslatePattern(string value, out string translated)
    {
        (string Pattern, string ResourceKey)[] patterns =
        [
            (@"^(.+) remaining$", "TimelineRemaining"),
            (@"^in (.+)$", "TimelineIn"),
            (@"^session: (.+)$", "TimelineSessionRemaining"),
            (@"^Transmit CQ 1/(\d+)$", "TimelineSendFirstCq"),
            (@"^Transmitting CQ (\d+)/(\d+)$", "TimelineTransmittingCq"),
            (@"^If there is no reply, CQ (\d+)/(\d+)$", "TimelineNoReplyNextCq"),
            (@"^Prepare CQ series (\d+)$", "TimelinePrepareCqSeries"),
            (@"^Pause before CQ series (\d+)\.$", "TimelinePauseBeforeCqSeries"),
            (@"^Pause before the next CQ series (\d+)\.$",
                "TimelinePauseBeforeNextCqSeries"),
            (@"^CQ series (\d+) is in progress; Agent confirms physical TX\.$",
                "TimelineCqSeriesPhysicalTx"),
            (@"^Reply window: up to (.+)\.$", "TimelineReplyWindow"),
            (@"^After CQ, wait up to (.+) for a reply\.$", "TimelineAfterCqReplyWindow"),
            (@"^After CQ, a reply window of up to (.+) opens\.$",
                "TimelineReplyWindowOpensAfterCq"),
            (@"^Next reply window: up to (.+)\.$", "TimelineNextReplyWindow"),
            (@"^After a listening pause of (.+)\.$", "TimelineAfterListeningPause"),
            (@"^Series (\d+) will end without a reply\.$", "TimelineSeriesEndsWithoutReply"),
            (@"^Selected (.+): restored the last settings for this band\.$",
                "BandRestored"),
            (@"^Selected (.+): suggested CW frequency; check the frequency and national band plan\.$",
                "BandSuggested"),
            (@"^Wait for the next fragment from (.+)\.$", "WaitNextFragmentFrom"),
            (@"^Activity detected; series (\d+) postponed$", "CqSeriesPostponed"),
            (@"^Series (\d+): listening before the next CQ calls$", "ListeningBeforeCqSeries"),
            (@"^Transmitting CQ (\d+)/(\d+) · series (\d+)$", "TransmittingCqInSeries"),
            (@"^CQ (\d+)/(\d+) sent · series (\d+); awaiting reply$",
                "CqSentWaitingReply"),
            (@"^Next step: CQ (\d+)/(\d+) in ([\d,.]+) s\.$",
                "NextCqCountdown"),
            (@"^On reply, start QSO; otherwise CQ (\d+)/(\d+) in ([\d,.]+) s\.$",
                "ReplyOrNextCqCountdown"),
            (@"^On reply, start QSO; otherwise listen again before series (\d+)\.$",
                "ReplyOrListenBeforeSeries"),
            (@"^Control acquired until (.+)\.$", "ControlAcquiredUntil"),
            (@"^CONTROL · you · until (.+)$", "ControlYouUntil"),
            (@"^CONTROL · (.+) · until (.+)$", "ControlClientUntil"),
            (@"^OBSERVING · controlled by (.+) · (.+)$", "ObservingControlledBy"),
            (@"^Control handoff requested from (.+); request valid until (.+)\.$",
                "ControlHandoffRequested"),
            (@"^Control transferred to client (.+); the new owner must confirm receipt\.$",
                "ControlTransferredTo"),
            (@"^Receive active · (.+)$", "ReceiveActiveInput"),
            (@"^(.+) is ready for an addressed message\. Automatic exchange starts only after AI robot is started and armed\.$",
                "AiProviderReady"),
            (@"^Session stopped: (.+)$", "SessionStopped"),
            (@"^AI robot finished: outcome=(.+), tx=(\d+)\.$", "AiRobotFinished"),
            (@"^CQ robot finished: outcome=(.+), tx=(\d+)\.$", "CqRobotFinished"),
            (@"^(\d+) characters sent; CAT confirmed TX→RX; radio restored\.$",
                "CharactersSentRadioRestored"),
            (@"^(.+) message copied to the clipboard\.$", "TrafficCopied"),
            (@"^(.+) · protocol (.+) · role (.+)$", "AgentProtocolRole"),
            (@"^(.+) · not connected$", "DeviceNotConnected"),
            (@"^(.+) · monitoring off$", "AudioMonitoringOff"),
            (@"^(.+) · (\d+) · USB audio saved$", "SavedHardwareSummary"),
            (@"^(.+): completed$", "OperationCompleted"),
            (@"^(.+) / (.+) s$", "TransmitDurationProgress")
        ];

        foreach ((string pattern, string resourceKey) in patterns)
        {
            Match match = Regex.Match(value, pattern, RegexOptions.CultureInvariant);
            if (!match.Success)
            {
                continue;
            }

            object?[] arguments = match.Groups
                .Cast<Group>()
                .Skip(1)
                .Select(static group => (object?)Translate(group.Value))
                .ToArray();
            translated = UiText.Format(resourceKey, arguments);
            return true;
        }

        translated = string.Empty;
        return false;
    }

    public static void Apply(DependencyObject root)
    {
        HashSet<DependencyObject> visited =
            new(ReferenceEqualityComparer.Instance);
        ApplyCore(root, visited);
    }

    public static void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        // Localize the initial visual tree before Show/ShowDialog can expose
        // source-language XAML for even a single frame.
        Apply(window);
        window.Loaded += static (sender, _) =>
        {
            if (sender is Window loadedWindow)
            {
                Apply(loadedWindow);
            }
        };
        window.ContentRendered += static (sender, _) =>
        {
            if (sender is Window renderedWindow)
            {
                Apply(renderedWindow);
            }
        };
    }

    private static void ApplyCore(
        DependencyObject root,
        HashSet<DependencyObject> visited)
    {
        if (!visited.Add(root))
        {
            return;
        }

        if (root is Window window && CanTranslateValue(window, Window.TitleProperty))
        {
            window.Title = Translate(window.Title);
        }
        if (root is TextBlock textBlock &&
            CanTranslateValue(textBlock, TextBlock.TextProperty) &&
            !textBlock.Inlines.OfType<Run>().Any(static run =>
                !CanTranslateValue(run, Run.TextProperty)))
        {
            textBlock.Text = Translate(textBlock.Text);
        }
        if (root is ContentControl contentControl &&
            CanTranslateValue(contentControl, ContentControl.ContentProperty) &&
            contentControl.Content is string content)
        {
            contentControl.Content = Translate(content);
        }
        if (root is HeaderedItemsControl headered &&
            CanTranslateValue(headered, HeaderedItemsControl.HeaderProperty) &&
            headered.Header is string header)
        {
            headered.Header = Translate(header);
        }
        if (root is HeaderedContentControl headeredContent &&
            CanTranslateValue(
                headeredContent,
                HeaderedContentControl.HeaderProperty) &&
            headeredContent.Header is string contentHeader)
        {
            headeredContent.Header = Translate(contentHeader);
        }
        if (root is Run run &&
            CanTranslateValue(run, Run.TextProperty))
        {
            run.Text = Translate(run.Text);
        }
        if (root is FrameworkElement element)
        {
            if (element.ContextMenu is DependencyObject contextMenu)
            {
                ApplyCore(contextMenu, visited);
            }
            if (element.ToolTip is string toolTip && CanTranslateValue(element, FrameworkElement.ToolTipProperty))
            {
                element.ToolTip = Translate(toolTip);
            }
            else if (element.ToolTip is DependencyObject toolTipObject)
            {
                ApplyCore(toolTipObject, visited);
            }
        }
        if (root is ItemsControl itemsControl && itemsControl.TemplatedParent is null && itemsControl.ItemsSource is null)
        {
            for (int index = 0; index < itemsControl.Items.Count; index++)
            {
                object item = itemsControl.Items[index];
                if (item is string itemText)
                {
                    string translatedItem = Translate(itemText);
                    if (!string.Equals(itemText, translatedItem, StringComparison.Ordinal))
                    {
                        itemsControl.Items[index] = translatedItem;
                    }
                }
                else if (item is DependencyObject dependencyItem)
                {
                    ApplyCore(dependencyItem, visited);
                }
            }
        }

        try
        {
            int children = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int index = 0; index < children; index++)
            {
                ApplyCore(
                    System.Windows.Media.VisualTreeHelper.GetChild(root, index),
                    visited);
            }
        }
        catch (InvalidOperationException)
        {
            // FrameworkContentElement instances participate only in the logical tree.
        }

        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject dependencyChild)
            {
                ApplyCore(dependencyChild, visited);
            }
        }
    }

    private static bool CanTranslateValue(DependencyObject target, DependencyProperty property) =>
        !IsTemplateGenerated(target) &&
        !BindingOperations.IsDataBound(target, property) &&
        !DependencyPropertyHelper.GetValueSource(target, property).IsExpression;

    private static bool IsTemplateGenerated(DependencyObject target)
    {
        for (DependencyObject? current = target; current is not null; current = LogicalTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement { TemplatedParent: not null } or
                FrameworkContentElement { TemplatedParent: not null }) return true;
        }
        return false;
    }
}
