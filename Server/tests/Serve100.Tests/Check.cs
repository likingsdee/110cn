using System.Buffers.Binary;
using System.Diagnostics;

namespace Serve100.Tests;

internal static class Check
{
    public static int Assertions;
    public static void True(bool condition,string message="Assertion failed") {Interlocked.Increment(ref Assertions);if(!condition)throw new InvalidOperationException(message);}
    public static void False(bool condition,string message="Assertion failed") => True(!condition,message);
    public static void Equal<T>(T expected,T actual) => True(EqualityComparer<T>.Default.Equals(expected,actual),$"Expected {expected}, got {actual}");
    public static void Bytes(byte[] expected,byte[] actual)=>True(expected.AsSpan().SequenceEqual(actual),"Byte mismatch");
    internal static void ConsumableSlot(byte[] body,ushort slot,uint template,uint count)
    {
        Equal(156,body.Length);Equal((byte)0,body[0]);
        Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)));
        Equal(slot,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3)));
        Equal(count==0?uint.MaxValue:template,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5)));
        Equal(count,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(9)));
    }
    public static void Throws<T>(Action action) where T:Exception
    { try {action();} catch(T) {Interlocked.Increment(ref Assertions);return;}throw new InvalidOperationException("Expected "+typeof(T).Name); }
    public static async Task ThrowsAsync<T>(Func<Task> action) where T:Exception
    { try {await action();} catch(T) {Interlocked.Increment(ref Assertions);return;}throw new InvalidOperationException("Expected "+typeof(T).Name); }
    public static async Task Eventually(Func<bool> condition,string message="Condition timed out")
    {var watch=Stopwatch.StartNew();while(!condition()){if(watch.Elapsed>TimeSpan.FromSeconds(10))throw new TimeoutException(message);await Task.Delay(10);}True(true);}
}
