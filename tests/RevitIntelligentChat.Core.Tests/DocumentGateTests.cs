using System;
using NetIntelligentChat.Core.Tools;
using RevitIntelligentChat.Plugin.Hosting;
using Xunit;

namespace RevitIntelligentChat.Core.Tests
{
    public sealed class DocumentGateTests
    {
        private sealed class Doc
        {
            public string Name;
            public bool Open = true;
        }

        private readonly Doc _tower = new Doc { Name = "Tower" };
        private readonly Doc _family = new Doc { Name = "Family" };
        private readonly DocumentGate<Doc> _gate;
        private Doc _active;
        private string _forbidden;
        private bool _canLook = true;

        public DocumentGateTests()
        {
            _active = _tower;
            _gate = new DocumentGate<Doc>(d => d.Open, d => d.Name, name => name != _forbidden, () => _canLook);
        }

        private string Call(bool looks = false, Action work = null) => _gate.Run(() => _active, looks, () =>
        {
            work?.Invoke();
            return "done";
        });

        [Fact]
        public void After_the_user_switched_nothing_runs_until_the_agent_has_looked()
        {
            Call();
            _active = _family;
            var ran = false;

            var failure = Assert.Throws<ToolFailure>(() => Call(work: () => ran = true));
            Assert.Contains("“Family”", failure.Message);
            Assert.Contains("“Tower”", failure.Message);
            Assert.Contains("get_active_context", failure.Message);
            Assert.Throws<ToolFailure>(() => Call(work: () => ran = true)); // a second try does not help
            Assert.False(ran);

            Call(looks: true);
            Assert.Equal("done", Call());
        }

        [Fact]
        public void A_switch_made_by_the_agent_does_not_stop_it()
        {
            Call();
            Call(work: () => _active = _family); // open_document, create_family_document
            Assert.Equal("done", Call());
            Call(work: () =>
            {
                _active = _tower; // close_document
                _family.Open = false;
            });
            Assert.Equal("done", Call());
        }

        [Fact]
        public void A_look_that_failed_does_not_count()
        {
            Call();
            _active = _family;
            Assert.Throws<InvalidOperationException>(() => Call(looks: true, work: () => throw new InvalidOperationException()));
            Assert.Throws<ToolFailure>(() => Call());
        }

        [Fact]
        public void The_first_call_of_a_session_and_the_way_back_are_free()
        {
            _active = _family;
            Assert.Equal("done", Call());
            _active = _tower;
            _active = _family; // the user looked elsewhere between two calls
            Assert.Equal("done", Call());
        }

        [Fact]
        public void Without_the_tool_to_look_one_refusal_that_names_the_document_is_enough()
        {
            Call();
            _canLook = false;
            _active = _family;
            var failure = Assert.Throws<ToolFailure>(() => Call());
            Assert.Contains("“Family”", failure.Message);
            Assert.Contains("“Tower”", failure.Message);
            Assert.DoesNotContain("get_active_context", failure.Message);
            Assert.Equal("done", Call());
            Assert.Equal(1, _gate.Changes);
        }

        [Fact]
        public void Changes_counts_other_documents_only()
        {
            Call();
            Call();
            Assert.Equal(0, _gate.Changes); // the first document is not a change
            _active = _family;
            Assert.Throws<ToolFailure>(() => Call());
            Assert.Equal(0, _gate.Changes); // the agent does not work there yet
            Call(looks: true);
            Assert.Equal(1, _gate.Changes);
            Call(work: () => _active = _tower);
            Assert.Equal(2, _gate.Changes);
        }

        [Fact]
        public void A_closed_document_is_not_the_known_one()
        {
            Call();
            _tower.Open = false;
            Assert.Throws<ToolFailure>(() => Call());
            _active = null;
            Assert.Contains("now none", Assert.Throws<ToolFailure>(() => Call()).Message);
            Call(looks: true);
            Assert.Equal("done", Call());
        }

        [Fact]
        public void A_document_the_user_does_not_allow_cannot_be_read_at_all()
        {
            Call();
            _forbidden = "Family";
            _active = _family;
            Assert.Contains("does not allow", Assert.Throws<ToolFailure>(() => Call(looks: true)).Message);
            Assert.False(_gate.IsAllowed(_family)); // nor found by its name while another one is active
            Assert.True(_gate.IsAllowed(_tower));
            _active = _tower;
            Assert.Equal("done", Call());
        }
    }
}
