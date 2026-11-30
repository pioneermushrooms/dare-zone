using MoonSharp.Interpreter;

namespace Dare.Arenas.Core.Scripting;

/// <summary>Builds a locked-down MoonSharp script with a budget attached.</summary>
public static class ScriptSandbox
{
    private const CoreModules Modules = CoreModules.Basic | CoreModules.GlobalConsts | CoreModules.TableIterators |
        CoreModules.Metatables | CoreModules.String | CoreModules.Table | CoreModules.Math | CoreModules.ErrorHandling;

    private static readonly string[] Removed =
    [
        "collectgarbage", "load", "loadsafe", "loadfile", "loadfilesafe", "dofile", "require", "print",
        "_MOONSHARP", "package", "rawset", "rawget", "rawequal", "rawlen", "getmetatable",
    ];

    public static Script Create(ScriptBudget budget)
    {
        var script = new Script(Modules);
        foreach (var name in Removed) script.Globals.Remove(name);
        script.Globals.Get("string").Table.Remove("dump");

        // The built-in setmetatable would let a script replace a metatable marked __metatable.
        script.Globals["setmetatable"] = (Func<Table, Table?, Table>)((t, mt) =>
        {
            if (t.MetaTable?.Get("__metatable").IsNotNil() == true)
                throw new ScriptRuntimeException("cannot change a protected metatable");
            t.MetaTable = mt;
            return t;
        });

        ScriptLibrary.Install(script, budget);
        script.AttachDebugger(budget);
        return script;
    }
}
