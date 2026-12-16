using System;
using System.Collections.Generic;
using System.Linq;
namespace WeChatTaskAssistant
{
    public class ChatLine
    {
        public string Text { get; set; }
        public string Speaker { get; set; }
        public bool? Mine { get; set; }
    }
    public class Candidate
    {
        public bool Ai { get; set; }
        // Review only; neither the OCR text nor its rewrite is an Entry field.
        public string Cleaned { get; set; } = "";
        public string Uncertain { get; set; } = "";
        public int[] EvidenceIds { get; set; } = Array.Empty<int>();
        public string DraftId { get; set; }
        public string Project { get; set; }
        public string Change { get; set; }
        public string Title { get; set; }
        public string Person { get; set; }
        public string Kind { get; set; }
        public DateTime? Due { get; set; }
        public string Source { get; set; }
        public bool Update { get; set; }
        public string Hint { get; set; }
    }
    public class ProgressNote
    {
        public DateTime At { get; set; }
        public string Text { get; set; }
    }
    public class Entry
    {
        public DateTime? LastFollow { get; set; }
        public int FollowCount { get; set; }
        public bool Inbox { get; set; }
        public string InboxChange { get; set; } = "";
        public string Project { get; set; }
        public bool Cancelled { get; set; }
        public List<ProgressNote> History { get; set; } = new List<ProgressNote>();
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; }
        public string Kind { get; set; } = "todo";
        public string Person { get; set; }
        public DateTime? Due { get; set; }
        public DateTime? Remind { get; set; }
        public DateTime? DoneAt { get; set; }
        public DateTime Created { get; set; } = DateTime.Now;
        public Entry Copy()
        {
            var copy=(Entry)MemberwiseClone();
            copy.History=(History??new List<ProgressNote>()).Select(n=>new ProgressNote{At=n.At,Text=n.Text}).ToList();
            return copy;
        }
    }
}
