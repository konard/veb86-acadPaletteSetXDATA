using System;

namespace Teigha.Runtime;

// WPF reads assembly attributes before loading BAML. Only the standalone smoke
// executable references this test double. The release project uses the real API.
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class ExtensionApplicationAttribute : Attribute
{
    public ExtensionApplicationAttribute(Type application) { }
}

[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class CommandClassAttribute : Attribute
{
    public CommandClassAttribute(Type commands) { }
}
