using System.Text.Json.Serialization;

namespace LoxoneStudio.Core;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Scalar), "scalar")]
[JsonDerivedType(typeof(Structure), "struct")]
[JsonDerivedType(typeof(FixedArray), "array")]
public abstract record SignalType;
public sealed record Scalar(SignalKind Kind) : SignalType;
public enum SignalKind { Boolean, Number, Text, Duration, Percentage, Execution }
public sealed record Structure(string Name, IReadOnlyList<Field> Fields) : SignalType;
public sealed record FixedArray(SignalType Element, int Length) : SignalType;
public sealed record Field(string Name, SignalType Type);

public enum Scope { Local, Instance, Global }
public sealed record Variable(string Name, SignalType Type, Scope Scope, bool Remanent = false);

// An instance with Count set is always an array, even when Count is one.
public sealed record Instance(string Name, Definition Definition, int? Count = null);
// For repeated wires, [] in either endpoint denotes the current compile-time index.
public sealed record Wire(string From, string To, int? Count = null);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Function), "function")]
[JsonDerivedType(typeof(NativeBlock), "native")]
public abstract record Definition(string Name, IReadOnlyList<Field> Inputs, IReadOnlyList<Field> Outputs);
public sealed record NativeBlock(string Name, IReadOnlyList<Field> Inputs, IReadOnlyList<Field> Outputs)
    : Definition(Name, Inputs, Outputs);
public sealed record Function(string Name, IReadOnlyList<Field> Inputs, IReadOnlyList<Field> Outputs,
    IReadOnlyList<Instance> Instances, IReadOnlyList<Wire> Wires, IReadOnlyList<Variable> Variables)
    : Definition(Name, Inputs, Outputs);
public sealed record StudioProgram(Function Root, IReadOnlyList<Variable> Globals);
