using System;
using System.Collections.Generic;
using System.Text;

namespace AzureOpenAiRateLimiting.Core.Configuration
{
    public sealed record HangfireOptions
    {
        public const string SectionName = "Hangfire";
        public int WorkerCount { get; set; } = 4;
        public string[] Queues { get; set; } = new[] { "background", "default" };
    }
}
