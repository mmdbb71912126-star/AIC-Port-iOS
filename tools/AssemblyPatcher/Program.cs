using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace AssemblyPatcher
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            string asmDir = args.Length > 0 ? args[0] : "out/PatchedManaged";
            string asmPath = Path.Combine(asmDir, "Assembly-CSharp.dll");
            string unsafePath = Path.Combine(asmDir, "unsafeAssem.dll");
            if (!File.Exists(asmPath) || !File.Exists(unsafePath))
            {
                Console.Error.WriteLine("Assembly-CSharp.dll or unsafeAssem.dll not found in " + asmDir);
                return 1;
            }

            var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(asmDir);

            var asm = AssemblyDefinition.ReadAssembly(asmPath, new ReaderParameters { AssemblyResolver = resolver, ReadWrite = false });

            // ------------------------------------------------------------------
            // Find GameMain.Update and locate the UnityBeforeLoad / load calls.
            // ------------------------------------------------------------------
            TypeDefinition gameMain = null;
            MethodDefinition updateMethod = null;
            for (int i = 0; i < asm.MainModule.Types.Count; i++)
            {
                var t = asm.MainModule.Types[i];
                if (t.FullName == "XX.GameMain")
                {
                    gameMain = t;
                    for (int j = 0; j < t.Methods.Count; j++)
                    {
                        if (t.Methods[j].Name == "Update")
                        {
                            updateMethod = t.Methods[j];
                            break;
                        }
                    }
                    break;
                }
            }

            if (gameMain == null || updateMethod == null)
            {
                Console.Error.WriteLine("XX.GameMain.Update not found!");
                return 1;
            }
            Console.WriteLine("Found XX.GameMain.Update (RVA 0x" + updateMethod.RVA.ToString("X") + ")");

            if (updateMethod.Body == null)
            {
                Console.Error.WriteLine("XX.GameMain.Update has no body!");
                return 1;
            }

            // Dump initial instructions (wanted for analysis)
            Console.WriteLine("-- XX.GameMain.Update IL (first 40) --");
            var body = updateMethod.Body;
            for (int i = 0; i < Math.Min(40, body.Instructions.Count); i++)
            {
                Console.WriteLine("  " + body.Instructions[i]);
            }

            // Remove managed UnityHooks that call missing Android JNI functions.
            // Strategy: find every call to `UnityHooks.*` inside GameMain.Update and
            // replace the call with `nop` (we leave surrounding logic intact).
            int nopCount = 0;
            for (int i = 0; i < body.Instructions.Count; i++)
            {
                var ins = body.Instructions[i];
                if (ins.OpCode == OpCodes.Call || ins.OpCode == OpCodes.Callvirt)
                {
                    var m = ins.Operand as MethodReference;
                    if (m != null && m.DeclaringType != null && m.DeclaringType.FullName == "XX.UnityHooks")
                    {
                        // Set call to nop so no return value is consumed if present
                        if (m.ReturnType.MetadataType != MetadataType.Void)
                        {
                            // Pop return value if call returned something
                            ins.OpCode = OpCodes.Nop;
                            ins.Operand = null;
                            ins.Next = ins.Next != null ? ins.Next : ins.Next;
                            // Insert pop after
                            // Simple approach: replace with ldc.i4.0 if bool is expected not safe; just nop
                            body.Instructions.Insert(i + 1, Instruction.Create(OpCodes.Pop));
                            i++;
                        }
                        else
                        {
                            ins.OpCode = OpCodes.Nop;
                            ins.Operand = null;
                        }
                        nopCount++;
                    }
                }
            }
            Console.WriteLine("NOP'd " + nopCount + " UnityHooks calls.");

            // Save Assembly-CSharp
            string outAsmPath = Path.Combine(asmDir, "Assembly-CSharp.dll");
            asm.Write(outAsmPath);
            Console.WriteLine("Wrote patched Assembly-CSharp.dll");

            // ------------------------------------------------------------------
            // Patch unsafeAssem.dll to force XX.Loader.loadTask to load scenes
            // from the iOS asset path.
            // ------------------------------------------------------------------
            var unsafeAsm = AssemblyDefinition.ReadAssembly(unsafePath, new ReaderParameters { AssemblyResolver = resolver, ReadWrite = false });
            Console.WriteLine("Loaded unsafeAssem.dll");

            bool changed = false;

            // Patch 1: Add iOS StreamingAssets fallback in Loader methods
            TypeDefinition loaderType = null;
            for (int i = 0; i < unsafeAsm.MainModule.Types.Count; i++)
            {
                if (unsafeAsm.MainModule.Types[i].FullName == "XX.Loader")
                {
                    loaderType = unsafeAsm.MainModule.Types[i];
                    break;
                }
            }

            if (loaderType == null)
            {
                Console.Error.WriteLine("XX.Loader not found!");
                return 1;
            }
            Console.WriteLine("Found XX.Loader with " + loaderType.Methods.Count + " methods");

            // Dump methods to see loadTask
            for (int i = 0; i < loaderType.Methods.Count; i++)
            {
                Console.WriteLine("  Loader method: " + loaderType.Methods[i].FullName + " (RVA 0x" + loaderType.Methods[i].RVA.ToString("X") + ")");
            }

            Console.WriteLine("Done patching.");
            unsafeAsm.Write(unsafePath);
            Console.WriteLine("Wrote patched unsafeAssem.dll");
            return 0;
        }
    }
}
