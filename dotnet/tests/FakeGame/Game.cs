using System;
using System.Runtime.CompilerServices;

namespace FakeGame
{
    public class Enemy
    {
        public string Name = "slime";
    }

    /// <summary>"Game" code. Tests patch Update with Harmony from the test assembly (a mod).</summary>
    public static class World
    {
        public static Enemy Target = new Enemy();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Update() => Target.Name.Length;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Crash() => throw new InvalidOperationException("The game itself broke");

        /// <summary>Runs a callback from "game" code, like Unity calling a mod's MonoBehaviour.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Call(Action callback) => callback();

        /// <summary>Runs a callback and catches what it throws, like a loader catching a mod's exception.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Exception Catch(Action callback)
        {
            try { callback(); }
            catch (Exception e) { return e; }
            return null;
        }
    }
}
