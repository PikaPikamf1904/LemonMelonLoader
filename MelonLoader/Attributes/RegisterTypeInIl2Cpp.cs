using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace MelonLoader
{
    [AttributeUsage(AttributeTargets.Class)]
    public class RegisterTypeInIl2Cpp : Attribute //Naming violation?
    {
        internal static List<Assembly> registrationQueue = new List<Assembly>();
        internal static bool ready;
        internal bool LogSuccess = true;

        public RegisterTypeInIl2Cpp() { }
        public RegisterTypeInIl2Cpp(bool logSuccess) { LogSuccess = logSuccess; }

        public static void RegisterAssembly(Assembly asm)
        {
            if (!MelonUtils.IsGameIl2Cpp())
                return;

            if (!ready)
            {
                registrationQueue.Add(asm);
                return;
            }

            IEnumerable<Type> typeTbl = asm.GetValidTypes();
            if ((typeTbl == null) || (typeTbl.Count() <= 0))
                return;
            foreach (Type type in typeTbl)
                TryRegister(type, RegisterType);
        }

        /// <summary>A type that cannot be registered, for example because the game lacks its base class, must not stop the others.</summary>
        internal static void TryRegister(Type type, Action<Type> register)
        {
            try { register(type); }
            catch (Exception ex) { MelonLogger.Error($"Failed to register the type '{type.FullName}' in Il2Cpp:\n{ex}"); }
        }

        private static void RegisterType(Type type)
        {
            object[] attTbl = type.GetCustomAttributes(typeof(RegisterTypeInIl2Cpp), false);
            if ((attTbl == null) || (attTbl.Length <= 0))
                return;
            RegisterTypeInIl2Cpp att = (RegisterTypeInIl2Cpp)attTbl[0];
            if (att == null)
                return;
            InteropSupport.RegisterTypeInIl2CppDomain(type, att.LogSuccess);
        }

        internal static void SetReady()
        {
            ready = true;

            if (registrationQueue == null)
                return;

            foreach (var asm in registrationQueue)
                RegisterAssembly(asm);

            registrationQueue = null;
        }
    }
}