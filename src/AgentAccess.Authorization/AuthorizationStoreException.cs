using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentAccess.Core;

namespace AgentAccess.Authorization;

public sealed class AuthorizationStoreException : Exception
{
    public AuthorizationStoreException(string message)
        : base(message)
    {
    }

    public AuthorizationStoreException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
