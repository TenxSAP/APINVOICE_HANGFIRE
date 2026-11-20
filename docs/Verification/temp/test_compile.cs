
using System;
using System.IO;
using System.Reflection;

class Program {
    static Program() {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, args) => {
            string binDir = @"C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate\bin";
            string assemblyName = new AssemblyName(args.Name).Name + ".dll";
            string path = Path.Combine(binDir, assemblyName);
            if (File.Exists(path)) {
                return Assembly.LoadFrom(path);
            }
            return null;
        };
    }

    static void Main() {
        Run();
    }

    static void Run() {
        var asm = Assembly.Load("HangfireTemplate");
        Console.WriteLine("Loaded: " + asm.FullName);
        var type = asm.GetType("HangfireTemplate.Services.TaxillaSyncManager");
        Console.WriteLine("Type found: " + (type != null ? type.FullName : "NULL"));
        
        var methods = type.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        foreach (var m in methods) {
            if (m.Name.Contains("Build")) {
                Console.WriteLine("Method: " + m.Name + " params: " + m.GetParameters().Length);
            }
        }
    }
}
