using System;
using System.IO;
using System.Linq;
using System.Reflection;

// Arguments: the add-in's folder, another add-in's folder, then steps to run in order:
//   memory     the other add-in has loaded its System.Memory
//   byname     it has a handler that answers everyone by simple name: what is loaded, else sRvt's file
//   byfolder   it has a handler that answers everyone with the files in its folder
//   loadhalf   it has loaded System.Text.Json and System.Memory, but not System.Text.Encodings.Web
//   other      run its OtherAddin.dll, loaded with LoadFrom
//   pin        call JsonDependencies.PinTo, as a host would
//   linked     pin through the copy of AssemblyPin compiled into this program, as sRvt.Addin does
//   handlers   print the AssemblyResolve handlers in order
//   ask        ask for System.Memory from code that is not sRvt's, and print the answer
//   srvt       read and write a capture; sRvt.Model is loaded with LoadFrom, as Revit loads an add-in
//   srvtfile   the same with LoadFile, as the development harness does: the handlers are asked for everything
//   othersrvt, othersrvtfile   the same with the sRvt.Model in the other add-in's folder
//   share      code in sRvt's folder has its own System.Text.Json, and hands sRvt.Model a type of it
//   jsoncopy   print which System.Text.Json each loaded sRvt.Model uses, as the add-in's report finds it
//   loaded     list what is loaded
//   finalizers block the finalizer thread with a COM object, as a fresh Revit does, and let the capture's wait free it
// Each step that runs code prints its name and "ok" or the exception chain.
static class Program
{
    private static string _addin = "", _other = "";

    private static int Main(string[] args)
    {
        _addin = args[0];
        _other = args[1];

        foreach (var step in args.Skip(2))
        {
            switch (step)
            {
                case "memory": Assembly.LoadFrom(Path.Combine(_other, "System.Memory.dll")); break;
                case "byname": AppDomain.CurrentDomain.AssemblyResolve += AnswerByName; break;
                case "byfolder": AppDomain.CurrentDomain.AssemblyResolve += AnswerFromOther; break;
                case "loadhalf":
                    Assembly.LoadFrom(Path.Combine(_other, "System.Text.Json.dll"));
                    Assembly.LoadFrom(Path.Combine(_other, "System.Memory.dll"));
                    break;
                case "other": Try(step, RunOther); break;
                case "pin":
                    var model = Assembly.LoadFile(Path.Combine(_addin, "sRvt.Model.dll"));
                    Console.WriteLine("pin " + model.GetType("sRvt.Serialization.JsonDependencies", true).GetMethod("PinTo")!.Invoke(null, [_addin]));
                    break;
                case "linked": Console.WriteLine("linked " + sRvt.Serialization.AssemblyPin.Install(_addin)); break;
                case "handlers": PrintHandlers(); break;
                case "ask":
                    Console.WriteLine("ask " + Assembly.Load("System.Memory, Version=4.0.0.0, Culture=neutral, PublicKeyToken=cc7b13ffcd2ddd51").Location);
                    break;
                case "srvt": Try(step, () => UseSrvt(Assembly.LoadFrom, _addin)); break;
                case "srvtfile": Try(step, () => UseSrvt(Assembly.LoadFile, _addin)); break;
                case "othersrvt": Try(step, () => UseSrvt(Assembly.LoadFrom, _other)); break;
                case "othersrvtfile": Try(step, () => UseSrvt(Assembly.LoadFile, _other)); break;
                case "share":
                    var json = Assembly.LoadFrom(Path.Combine(_addin, "System.Text.Json.dll"));
                    UseSrvt(Assembly.LoadFrom, _addin);
                    var upgrade = Assembly.LoadFrom(Path.Combine(_addin, "sRvt.Model.dll")).GetType("sRvt.DocumentCaptureUpgradeStep", true);
                    var takesJson = typeof(Action<>).MakeGenericType(json.GetType("System.Text.Json.Nodes.JsonObject", true));
                    Console.WriteLine("share " + (upgrade.GetConstructor([typeof(int), takesJson]) != null));
                    break;
                case "jsoncopy":
                    foreach (var copy in AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == "sRvt.Model"))
                        Console.WriteLine($"{copy.Location} uses {sRvt.Addin.JsonCopy.UsedBy(copy)?.Location}");
                    break;
                case "loaded":
                    foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.GlobalAssemblyCache))
                        Console.WriteLine($"loaded {assembly.GetName().Name} {assembly.GetName().Version} {assembly.Location}");
                    break;
                case "finalizers": BlockedFinalizers.Run(); break;
                default: throw new ArgumentException(step);
            }
        }

        return 0;
    }

    private static void Try(string step, Func<string> run)
    {
        try
        {
            Console.WriteLine($"{step} ok {run()}");
        }
        catch (TargetInvocationException ex)
        {
            for (var cause = ex.InnerException; cause != null; cause = cause.InnerException)
                Console.WriteLine($"{step} {cause.GetType().Name}: {cause.Message}");
        }
    }

    private static string RunOther() =>
        (string)Assembly.LoadFrom(Path.Combine(_other, "OtherAddin.dll")).GetType("OtherAddin", true).GetMethod("Run")!.Invoke(null, null);

    private static string UseSrvt(Func<string, Assembly> load, string folder)
    {
        var model = load(Path.Combine(folder, "sRvt.Model.dll"));
        if (load == Assembly.LoadFile)
            load(Path.Combine(folder, "System.Text.Json.dll"));

        // CanonicalJson first: reflection runs its static initializer, if it has one, with only this program on the stack.
        var capture = Activator.CreateInstance(model.GetType("sRvt.DocumentCapture", true));
        model.GetType("sRvt.Serialization.CanonicalJson", true)
            .GetMethod("Serialize")!.MakeGenericMethod(capture.GetType()).Invoke(null, [capture]);
        model.GetType("sRvt.DocumentCaptureFile", true)
            .GetMethod("Parse", [typeof(string)])!
            .Invoke(null, ["{\"kind\":\"project\",\"schemaVersion\":2}"]);
        return Path.GetDirectoryName(model.Location)!;
    }

    private static Assembly? AnswerByName(object sender, ResolveEventArgs request)
    {
        var name = new AssemblyName(request.Name).Name;
        return AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name) ?? LoadIn(_addin, name);
    }

    private static Assembly? AnswerFromOther(object sender, ResolveEventArgs request) =>
        LoadIn(_other, new AssemblyName(request.Name).Name);

    private static Assembly? LoadIn(string folder, string name)
    {
        var path = Path.Combine(folder, name + ".dll");
        return File.Exists(path) ? Assembly.LoadFrom(path) : null;
    }

    private static void PrintHandlers()
    {
        var field = typeof(AppDomain).GetField("_AssemblyResolve", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var all = ((Delegate)field.GetValue(AppDomain.CurrentDomain)).GetInvocationList();
        Console.WriteLine("handlers " + string.Join(" ", all.Select(h => h.Method.DeclaringType!.Assembly.GetName().Name)));
    }
}
