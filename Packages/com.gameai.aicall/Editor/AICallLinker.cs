using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Compilation;
using UnityEditor.UnityLinker;

namespace GameAI.Calls.Editor
{
    // 参数和返回数据的公开成员可能只被反射访问，按工具签名保留项目里的数据类型。
    internal sealed class AICallLinker : IUnityLinkerProcessor
    {
        public int callbackOrder => 0;

        public string GenerateAdditionalLinkXmlFile(BuildReport report, UnityLinkerBuildPipelineData data)
        {
            var assemblies = new HashSet<string>(CompilationPipeline.GetAssemblies(AssembliesType.Player).Select(a => a.name));
            var payloads = new HashSet<Type>();
            foreach (var method in TypeCache.GetMethodsWithAttribute<AICallAttribute>())
            {
                if (!assemblies.Contains(method.Module.Assembly.GetName().Name)) continue;
                foreach (var parameter in method.GetParameters()) Collect(parameter.ParameterType, assemblies, payloads);
                Collect(method.ReturnType, assemblies, payloads);
            }

            CollectMembers(assemblies, payloads);
            var root = new XElement("linker");
            foreach (var group in payloads.GroupBy(t => t.Assembly.GetName().Name).OrderBy(g => g.Key))
            {
                var assembly = new XElement("assembly", new XAttribute("fullname", group.Key), new XAttribute("ignoreIfMissing", "1"));
                foreach (var type in group.OrderBy(t => t.FullName))
                    assembly.Add(new XElement("type", new XAttribute("fullname", type.FullName.Replace('+', '/')),
                        new XAttribute("preserve", "all")));
                root.Add(assembly);
            }
            string path = Path.GetFullPath("Library/AICall/link.xml");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            root.Save(path);
            return path;
        }

        private static void CollectMembers(HashSet<string> assemblies, HashSet<Type> payloads)
        {
            string runtime = typeof(AIStateAttribute).Assembly.GetName().Name;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic |
                                       BindingFlags.DeclaredOnly;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic || !assemblies.Contains(assembly.GetName().Name) ||
                    !assembly.GetReferencedAssemblies().Any(a => a.Name == runtime)) continue;
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types; }
                foreach (var type in types)
                {
                    if (type == null) continue;
                    foreach (var member in type.GetMembers(flags))
                    {
                        if (member is EventInfo && member.IsDefined(typeof(AIEventAttribute), false))
                            payloads.Add(type);
                        if (!member.IsDefined(typeof(AIStateAttribute), false)) continue;
                        if (member is FieldInfo field) Collect(field.FieldType, assemblies, payloads);
                        if (member is PropertyInfo property) Collect(property.PropertyType, assemblies, payloads);
                        if (member is MethodInfo method) Collect(method.ReturnType, assemblies, payloads);
                    }
                }
            }
        }

        private static void Collect(Type type, HashSet<string> assemblies, HashSet<Type> payloads)
        {
            if (type.IsArray) { Collect(type.GetElementType(), assemblies, payloads); return; }
            if (type.IsGenericType)
            {
                foreach (var arg in type.GetGenericArguments()) Collect(arg, assemblies, payloads);
                return;
            }
            if (type.ContainsGenericParameters || type.IsPointer || type.IsByRef ||
                !assemblies.Contains(type.Assembly.GetName().Name) ||
                typeof(UnityEngine.Object).IsAssignableFrom(type) || typeof(Delegate).IsAssignableFrom(type) ||
                !payloads.Add(type) || type.IsEnum) return;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            foreach (var field in type.GetFields(flags))
                if (!field.IsNotSerialized) Collect(field.FieldType, assemblies, payloads);
            foreach (var property in type.GetProperties(flags))
                if (property.GetIndexParameters().Length == 0) Collect(property.PropertyType, assemblies, payloads);
        }
    }
}
