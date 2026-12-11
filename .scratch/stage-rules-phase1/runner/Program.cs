using System.Reflection;

string assemblyPath = args[0];
var assembly = Assembly.LoadFrom(assemblyPath);
Type[] types;
try
{
    types = assembly.GetTypes();
}
catch (ReflectionTypeLoadException ex)
{
    types = ex.Types.Where(type => type is not null).Cast<Type>().ToArray();
}

int passed = 0;
int failed = 0;
foreach (Type type in types
    .Where(candidate => candidate.Namespace == "Pencil2.App.Tests.StageRules"
        && candidate.IsClass
        && !candidate.IsAbstract
        && candidate.GetConstructor(Type.EmptyTypes) is not null)
    .OrderBy(candidate => candidate.Name, StringComparer.Ordinal))
{
    foreach (MethodInfo method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public)
        .Where(candidate => candidate.GetCustomAttributes(inherit: false)
            .Any(attribute => attribute.GetType().Name is "FactAttribute" or "TheoryAttribute"))
        .OrderBy(candidate => candidate.Name, StringComparer.Ordinal))
    {
        object?[][] cases = InlineCases(method);
        foreach (object?[] arguments in cases)
        {
            string name = arguments.Length == 0
                ? method.Name
                : method.Name + "(" + string.Join(", ", arguments.Select(argument => argument ?? "null")) + ")";
            object? test = Activator.CreateInstance(type);
            try
            {
                object? result = method.Invoke(test, arguments.Length == 0 ? null : arguments);
                if (result is Task task)
                {
                    task.GetAwaiter().GetResult();
                }

                Console.WriteLine("PASS " + type.Name + "." + name);
                passed++;
            }
            catch (Exception ex)
            {
                Exception root = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
                Console.WriteLine("FAIL " + type.Name + "." + name);
                Console.WriteLine(root);
                failed++;
            }
        }
    }
}

Console.WriteLine($"passed={passed} failed={failed}");
return failed == 0 ? 0 : 1;

static object?[][] InlineCases(MethodInfo method)
{
    var cases = new List<object?[]>();
    foreach (object attribute in method.GetCustomAttributes(inherit: false))
    {
        if (attribute.GetType().Name != "InlineDataAttribute")
        {
            continue;
        }

        MethodInfo? getData = attribute.GetType().GetMethod("GetData");
        if (getData is null)
        {
            continue;
        }

        object? raw = getData.GetParameters().Length == 1
            ? getData.Invoke(attribute, [method])
            : getData.Invoke(attribute, null);
        if (raw is System.Collections.IEnumerable rows)
        {
            foreach (object? row in rows)
            {
                if (row is object?[] values)
                {
                    cases.Add(values);
                }
            }
        }
    }

    if (cases.Count == 0 && method.GetParameters().Length == 0)
    {
        return [[]];
    }

    return cases.ToArray();
}
