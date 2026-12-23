using System;

namespace OnRailed.Runtime
{
    public sealed class StrictModLoadException : InvalidOperationException
    {
        public StrictModLoadException(string message)
            : base(message)
        {
        }
    }
}
