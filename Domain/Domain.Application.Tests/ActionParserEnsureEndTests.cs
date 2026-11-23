using System.Reflection;
using System.Text;
using Xunit;

namespace PayrollEngine.Domain.Application.Tests;

/// <summary>
/// Tests of the end character handling of the action parser code buffer. The method is private to the
/// parser, so the tests call it by reflection.
/// </summary>
public class ActionParserEnsureEndTests
{
    // ReSharper disable once PossibleNullReferenceException
    private static readonly MethodInfo EnsureEndMethod = Assembly.Load("PayrollEngine.Domain.Scripting")
        .GetType("PayrollEngine.Domain.Scripting.Action.ActionParser", throwOnError: true)
        .GetMethod("EnsureEnd", BindingFlags.NonPublic | BindingFlags.Static, [typeof(StringBuilder), typeof(char), typeof(bool)]);

    private static string EnsureEnd(string code, char end, bool trim = true)
    {
        Assert.NotNull(EnsureEndMethod);
        var builder = new StringBuilder(code);
        EnsureEndMethod.Invoke(null, [builder, end, trim]);
        return builder.ToString();
    }

    [Theory]
    [InlineData("", ';', true, ";")]
    [InlineData("", ';', false, ";")]
    [InlineData("   ", ';', true, ";")]
    [InlineData("   ", ';', false, "   ;")]
    public void Empty_Or_Blank_Buffer_Gets_The_End_Character(string code, char end, bool trim, string expected) =>
        Assert.Equal(expected, EnsureEnd(code, end, trim));

    [Theory]
    [InlineData("var a = 1", ';', true, "var a = 1;")]
    [InlineData("var a = 1  ", ';', true, "var a = 1;")]
    [InlineData("var a = 1  ", ';', false, "var a = 1  ;")]
    [InlineData("var a = 1;", ';', true, "var a = 1;")]
    [InlineData("var a = 1;  ", ';', true, "var a = 1;")]
    public void Buffer_Ends_With_The_End_Character_Once(string code, char end, bool trim, string expected) =>
        Assert.Equal(expected, EnsureEnd(code, end, trim));
}
