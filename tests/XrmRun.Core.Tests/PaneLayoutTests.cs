using System.IO;
using System.Xml.Serialization;
using XrmRun.Core;
using Xunit;

namespace XrmRun.Core.Tests
{
    // Spec 10.1: the Explorer, the side pane and the log are resized and folded by their splitters; the layout is kept with the settings.
    public class PaneLayoutTests
    {
        const ResizablePane Explorer = ResizablePane.Explorer, Side = ResizablePane.SidePane, Log = ResizablePane.Log;
        const int Room = 2000;

        [Fact]
        public void Opens_at_the_defaults()
        {
            var layout = new PaneLayout();

            Assert.Equal(new[] { 230, 290, 150 }, new[] { layout.Shown(Explorer, Room), layout.Shown(Side, Room), layout.Shown(Log, Room) });
            Assert.False(layout.IsFolded(Explorer) || layout.IsFolded(Side) || layout.IsFolded(Log));
        }

        [Fact]
        public void A_drag_sets_the_size_within_the_minimum_and_the_room()
        {
            var layout = new PaneLayout();

            layout.Drag(Side, 400, Room);
            Assert.Equal(400, layout.Shown(Side, Room));
            layout.Drag(Side, 200, Room); // under the minimum, above its half
            Assert.Equal(240, layout.Shown(Side, Room));
            layout.Drag(Log, 900, 500); // more than the room the editor leaves
            Assert.Equal(500, layout.Shown(Log, Room));
        }

        [Fact]
        public void A_drag_past_half_the_minimum_folds_and_keeps_the_open_size()
        {
            var layout = new PaneLayout();
            layout.Drag(Explorer, 300, Room);

            Assert.Equal(0, PaneLayout.DragResult(Explorer, 79, Room));
            layout.Drag(Explorer, 79, Room);

            Assert.True(layout.IsFolded(Explorer));
            Assert.Equal(0, layout.Shown(Explorer, Room));
            Assert.Equal(300, layout.OpenSize(Explorer));
            layout.Drag(Explorer, 250, Room); // dragged back out: unfolds
            Assert.False(layout.IsFolded(Explorer));
            Assert.Equal(250, layout.Shown(Explorer, Room));
        }

        [Fact]
        public void Folding_and_unfolding_brings_the_size_back()
        {
            var layout = new PaneLayout();
            layout.Drag(Log, 260, Room);

            layout.Toggle(Log);
            Assert.Equal(0, layout.Shown(Log, Room));
            layout.Toggle(Log);

            Assert.Equal(260, layout.Shown(Log, Room));
        }

        [Fact]
        public void Reset_unfolds_at_the_default_size()
        {
            var layout = new PaneLayout();
            layout.Drag(Side, 500, Room);
            layout.Toggle(Side);

            layout.Reset(Side);

            Assert.False(layout.IsFolded(Side));
            Assert.Equal(290, layout.Shown(Side, Room));
        }

        [Fact]
        public void Arrow_keys_move_by_a_step_fold_at_the_minimum_and_open_at_the_minimum()
        {
            var layout = new PaneLayout();

            layout.Move(Log, grow: true, big: false, max: Room);
            Assert.Equal(170, layout.Shown(Log, Room));
            layout.Move(Log, grow: false, big: true, max: Room);
            Assert.Equal(90, layout.Shown(Log, Room));
            layout.Move(Log, grow: false, big: false, max: Room);
            Assert.Equal(80, layout.Shown(Log, Room));
            layout.Move(Log, grow: false, big: false, max: Room);
            Assert.True(layout.IsFolded(Log));
            layout.Move(Log, grow: true, big: false, max: Room);
            Assert.Equal(80, layout.Shown(Log, Room));
        }

        [Fact]
        public void A_saved_size_larger_than_the_room_is_shown_smaller_and_kept()
        {
            var layout = new PaneLayout { ExplorerWidth = 1500 };

            Assert.Equal(600, layout.Shown(Explorer, 600));
            Assert.Equal(160, layout.Shown(Explorer, 50)); // never under the minimum
            Assert.Equal(1500, layout.Shown(Explorer, Room)); // the window grew back
        }

        [Fact]
        public void A_hand_edited_size_out_of_range_gives_the_default()
        {
            var layout = new PaneLayout { ExplorerWidth = -5, SidePaneWidth = 0, LogHeight = 99999 };

            Assert.Equal(new[] { 230, 290, 150 }, new[] { layout.Shown(Explorer, Room), layout.Shown(Side, Room), layout.Shown(Log, Room) });
        }

        [Fact]
        public void Comes_back_the_same_from_the_settings_XML()
        {
            var settings = new XrmRunSettings();
            settings.Panes.Drag(Explorer, 310, Room);
            settings.Panes.Toggle(Side);
            settings.Panes.Drag(Log, 220, Room);
            var serializer = new XmlSerializer(typeof(XrmRunSettings));
            string xml;
            using (var writer = new StringWriter())
            {
                serializer.Serialize(writer, settings);
                xml = writer.ToString();
            }

            XrmRunSettings back;
            using (var reader = new StringReader(xml)) back = (XrmRunSettings)serializer.Deserialize(reader);

            Assert.Equal(310, back.Panes.Shown(Explorer, Room));
            Assert.True(back.Panes.IsFolded(Side));
            Assert.Equal(290, back.Panes.OpenSize(Side));
            Assert.Equal(220, back.Panes.Shown(Log, Room));
        }

        [Fact]
        public void Settings_saved_before_the_panes_existed_load_the_defaults()
        {
            var xml = "<?xml version=\"1.0\"?>\r\n<XrmRunSettings><EditorFontSize>12</EditorFontSize></XrmRunSettings>";

            XrmRunSettings back;
            using (var reader = new StringReader(xml)) back = (XrmRunSettings)new XmlSerializer(typeof(XrmRunSettings)).Deserialize(reader);

            Assert.Equal(230, back.Panes.Shown(Explorer, Room));
            Assert.False(back.Panes.IsFolded(Log));
        }

        [Fact]
        public void A_copy_does_not_share_changes()
        {
            var layout = new PaneLayout();
            var copy = layout.Copy();

            copy.Toggle(Log);

            Assert.False(layout.IsFolded(Log));
        }
    }
}
