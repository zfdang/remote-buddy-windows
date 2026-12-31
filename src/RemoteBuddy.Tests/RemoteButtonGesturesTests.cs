// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public sealed class RemoteButtonGesturesTests
{
    private sealed class Fixture
    {
        public List<ButtonAction> Fired { get; } = new();
        public RemoteButtonGestures Gestures { get; }
        public ButtonMapping Mapping { get; set; } = new()
        {
            Button = RemoteButton.Up,
            SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ArrowUp }
        };
        private readonly Dictionary<int, Action> _timers = new();
        private int _now;

        public Fixture()
        {
            Gestures = new RemoteButtonGestures((delay, action) =>
            {
                var deadline = _now + delay;
                _timers.Add(deadline, action);
                return () => _timers.Remove(deadline);
            }, assignment => Fired.Add(assignment.Action));
        }

        public void Down() => Gestures.HandleDown(Mapping);
        public void DownSingleClickOnly() => Gestures.HandleDown(Mapping, singleClickOnly: true);
        public void Up() => Gestures.HandleUp(Mapping.Button);
        public void Tap() { Down(); Up(); }

        public void Advance(int milliseconds)
        {
            int target = _now + milliseconds;
            while (_timers.Count > 0 && _timers.Keys.Min() <= target)
            {
                _now = _timers.Keys.Min();
                _timers.Remove(_now, out var action);
                action!();
            }
            _now = target;
        }
    }

    [Fact]
    public void UnambiguousClickFiresImmediatelyAndIgnoresDuplicateDown()
    {
        var fixture = new Fixture();
        fixture.Down();
        fixture.Down();
        Assert.Equal([ButtonAction.ArrowUp], fixture.Fired);
        fixture.Up();
        fixture.Tap();
        Assert.Equal([ButtonAction.ArrowUp, ButtonAction.ArrowUp], fixture.Fired);
    }

    [Fact]
    public void G10SDeleteDefaultRepeatsWhileHeldAndStopsOnRelease()
    {
        var fixture = new Fixture
        {
            Mapping = RemoteDevice.CreateDefaultMappings(RemoteModelType.G10SProBT)
                .Single(mapping => mapping.Button == RemoteButton.Delete)
        };

        fixture.Down();
        fixture.Advance(450);
        fixture.Up();
        fixture.Advance(1000);

        Assert.Equal([ButtonAction.DeleteBackward, ButtonAction.DeleteBackward, ButtonAction.DeleteBackward], fixture.Fired);
    }

    [Theory]
    [InlineData(RemoteButton.PageUp, ButtonAction.PageUp)]
    [InlineData(RemoteButton.PageDown, ButtonAction.PageDown)]
    public void G10SPageDefaultRepeatsWhileHeldAndStopsOnRelease(RemoteButton button, ButtonAction expectedAction)
    {
        var fixture = new Fixture
        {
            Mapping = RemoteDevice.CreateDefaultMappings(RemoteModelType.G10SProBT)
                .Single(mapping => mapping.Button == button)
        };

        fixture.Down();
        fixture.Advance(450);
        fixture.Up();
        fixture.Advance(1000);

        Assert.Equal([expectedAction, expectedAction, expectedAction], fixture.Fired);
    }

    [Fact]
    public void HoldingCycleVoiceInputModeDoesNotRepeatIt()
    {
        var fixture = new Fixture();
        fixture.Mapping.SingleClick = new ConfiguredButtonAction { Action = ButtonAction.CycleVoiceInputMode };
        fixture.Mapping.LongPress = new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick };

        fixture.Down();
        fixture.Advance(2000);
        fixture.Up();

        Assert.Equal([ButtonAction.CycleVoiceInputMode], fixture.Fired);
    }

    [Fact]
    public void HoldingSystemPowerDoesNotRepeatSleepRequests()
    {
        var fixture = new Fixture();
        fixture.Mapping.SingleClick = new ConfiguredButtonAction { Action = ButtonAction.SystemPower };
        fixture.Mapping.LongPress = new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick };

        fixture.Down();
        fixture.Advance(2000);
        fixture.Up();

        Assert.Equal([ButtonAction.SystemPower], fixture.Fired);
    }

    [Fact]
    public void DoubleClickReplacesPendingSingleClick()
    {
        var fixture = new Fixture();
        fixture.Mapping.DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.ScrollUp };
        fixture.Tap();
        fixture.Advance(299);
        Assert.Empty(fixture.Fired);
        fixture.Advance(1);
        Assert.Equal([ButtonAction.ArrowUp], fixture.Fired);

        fixture.Tap();
        fixture.Advance(100);
        fixture.Tap();
        fixture.Advance(300);
        Assert.Equal([ButtonAction.ArrowUp, ButtonAction.ScrollUp], fixture.Fired);
    }

    [Fact]
    public void ForegroundChangeDiscardsPendingClickAndStartsNewGesture()
    {
        var fixture = new Fixture();
        fixture.Mapping.DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.Copy };
        int foreground = 1;
        fixture.Gestures.HandleDown(fixture.Mapping, () => foreground == 1);
        fixture.Up();

        foreground = 2;
        var second = fixture.Mapping.Clone();
        second.SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ScrollDown };
        fixture.Gestures.HandleDown(second, () => foreground == 2);
        fixture.Up();
        fixture.Advance(300);

        Assert.Equal([ButtonAction.ScrollDown], fixture.Fired);
    }

    [Fact]
    public void GeneralAndApplicationSpecificClicksDoNotCombine()
    {
        var fixture = new Fixture();
        fixture.Mapping.DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.Copy };
        fixture.Tap();

        var scoped = fixture.Mapping.Clone();
        scoped.SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ScrollDown };
        fixture.Gestures.HandleDown(scoped, () => true, @"C:\Browser\browser.exe");
        fixture.Up();
        fixture.Advance(300);

        Assert.Equal([ButtonAction.ScrollDown], fixture.Fired);
    }

    [Fact]
    public void TwoWindowsOfTheSameApplicationCanCompleteOneDoubleClick()
    {
        var fixture = new Fixture();
        fixture.Mapping.DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.Copy };
        fixture.Gestures.HandleDown(fixture.Mapping, () => true, @"C:\Browser\browser.exe");
        fixture.Up();

        fixture.Gestures.HandleDown(fixture.Mapping, () => true, @"c:\browser\Browser.exe");
        fixture.Up();
        fixture.Advance(300);

        Assert.Equal([ButtonAction.Copy], fixture.Fired);
    }

    [Fact]
    public void LongPressFiresOnceAndSuppressesBothClicksOnRelease()
    {
        var fixture = new Fixture();
        fixture.Mapping.LongPress = new ConfiguredButtonAction { Action = ButtonAction.CommandReturn };
        fixture.Mapping.DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.ScrollUp };
        fixture.Tap();
        fixture.Advance(100);
        fixture.Down();
        fixture.Advance(549);
        Assert.Empty(fixture.Fired);
        fixture.Advance(1);
        Assert.Equal([ButtonAction.CommandReturn], fixture.Fired);
        fixture.Up();
        fixture.Advance(500);
        Assert.Equal([ButtonAction.CommandReturn], fixture.Fired);
    }

    [Fact]
    public void HoldingRepeatWithDoubleClickCancelsTheDeferredClickAndStopsOnRelease()
    {
        var fixture = new Fixture();
        fixture.Mapping.LongPress = new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick };
        fixture.Mapping.DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.ScrollUp };
        fixture.Down();
        fixture.Advance(450);
        fixture.Up();
        fixture.Advance(500);
        Assert.Equal([ButtonAction.ArrowUp, ButtonAction.ArrowUp], fixture.Fired);

        fixture.Tap();
        fixture.Gestures.Reset();
        fixture.Advance(1000);
        Assert.Equal([ButtonAction.ArrowUp, ButtonAction.ArrowUp], fixture.Fired);
    }

    [Fact]
    public void DirectPassthroughIgnoresGestureRecognizer()
    {
        var fixture = new Fixture();
        fixture.Mapping.SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough };
        fixture.Mapping.DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.ScrollUp };
        fixture.Tap();
        fixture.Advance(500);
        Assert.Empty(fixture.Fired);
    }

    [Fact]
    public void CancelledStaleCallbackDoesNotFireOrRescheduleRepeat()
    {
        var queued = new List<(Action Invoke, Action Cancel)>();
        var fired = new List<ButtonAction>();
        var gestures = new RemoteButtonGestures(
            (_, cb) =>
            {
                Action cancel = () => { };
                queued.Add((cb, cancel));
                return () => { };
            },
            a => fired.Add(a.Action));

        var mapping = new ButtonMapping
        {
            Button = RemoteButton.Down,
            SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ArrowDown },
            LongPress = new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick }
        };

        gestures.HandleDown(mapping);
        Assert.Single(fired);
        Assert.Single(queued);

        gestures.HandleUp(RemoteButton.Down);
        queued[0].Invoke();
        Assert.Single(fired);
        Assert.Single(queued);
    }

    [Fact]
    public void ReentrantReleaseDuringSingleClickFireDoesNotFireTwice()
    {
        RemoteButtonGestures? gestures = null;
        int fireCount = 0;
        var mapping = new ButtonMapping
        {
            Button = RemoteButton.Ok,
            SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ReturnKey }
        };

        gestures = new RemoteButtonGestures(
            (_, _) => () => { },
            _ =>
            {
                fireCount++;
                gestures!.HandleUp(RemoteButton.Ok);
            });

        gestures.HandleDown(mapping);
        Assert.Equal(1, fireCount);
    }

    [Fact]
    public void SingleClickOnlyIgnoresConfiguredDoubleAndLongPress()
    {
        var fixture = new Fixture();
        fixture.Mapping.Button = RemoteButton.Back;
        fixture.Mapping.SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Escape };
        fixture.Mapping.DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.TaskView };
        fixture.Mapping.LongPress = new ConfiguredButtonAction { Action = ButtonAction.DeleteLine };

        fixture.DownSingleClickOnly();
        Assert.Equal([ButtonAction.Escape], fixture.Fired);
        fixture.Advance(1000);
        fixture.Up();

        // Two quick taps must not wait for DoubleClick or schedule a delayed SingleClick.
        fixture.DownSingleClickOnly();
        fixture.Up();
        fixture.DownSingleClickOnly();
        fixture.Up();
        Assert.Equal([ButtonAction.Escape, ButtonAction.Escape, ButtonAction.Escape], fixture.Fired);

        fixture.Advance(1000);
        Assert.Equal(3, fixture.Fired.Count);
    }
}
