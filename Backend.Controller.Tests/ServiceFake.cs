using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;

namespace PayrollEngine.Backend.Controller.Tests;

/// <summary>Fake of a service interface, answering the calls by method name and recording them</summary>
public class ServiceFake : DispatchProxy
{
    private string serviceName;
    private Func<string, object[], object> handler;
    private List<string> calls;

    /// <summary>Create a fake</summary>
    /// <param name="handler">The call handler: method name and arguments to the result value</param>
    /// <param name="calls">The recorded calls, as interface and method name</param>
    public static T Create<T>(Func<string, object[], object> handler, List<string> calls) where T : class
    {
        var fake = Create<T, ServiceFake>();
        var serviceFake = (ServiceFake)(object)fake;
        serviceFake.serviceName = typeof(T).Name;
        serviceFake.handler = handler;
        serviceFake.calls = calls;
        return fake;
    }

    /// <inheritdoc />
    protected override object Invoke(MethodInfo targetMethod, object[] args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        calls.Add($"{serviceName}.{targetMethod.Name}");
        var result = handler(targetMethod.Name, args);

        // asynchronous result
        var returnType = targetMethod.ReturnType;
        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            return typeof(Task).GetMethod(nameof(Task.FromResult))!
                .MakeGenericMethod(returnType.GetGenericArguments()[0])
                .Invoke(null, [result]);
        }
        return result;
    }
}
