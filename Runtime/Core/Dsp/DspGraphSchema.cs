namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Declares each kind of object in a graph document with one field for each key. <see cref="DspGraphJson"/> writes and
    /// reads the fields and refuses every other key, and the specification lists them. The settings of a source or an
    /// effect, which are in <see cref="Settings"/>, come from <see cref="DspNodeRegistry"/>.
    /// </summary>
    internal static class DspGraphSchema
    {
        internal static readonly DspJsonField<string> NodeName = Text("name", "a name that is not blank and that no other node of the graph has");
        internal static readonly DspJsonField<string> Type = Text("type", "a \"type\" from \"nodes\"; the \"object\" there names the keys that go with it");
        internal static readonly DspJsonField<DspJsonValue> Settings = Object("properties", "the settings of this \"type\"; its \"properties\" in \"nodes\" list them");

        internal static readonly DspJsonField<string> Knob = Text("knob", "the \"name\" of an exposed knob of the module");
        internal static readonly DspJsonField<float> KnobValueNumber = Number("value", "a value from the \"minimumValue\" to the \"maximumValue\" of the knob");
        internal static readonly DspJsonObject KnobValue = new("knob value", Knob, KnobValueNumber);

        internal static readonly DspJsonField<string> ModuleId = Text(
            "module",
            $"the identifier of another graph, such as the GUID of its asset in Unity; a module can hold a module, up to {DspModuleFlattener.MaximumModuleDepth} deep, but not itself"
        );
        internal static readonly DspJsonField<string> ModuleName = Text("moduleName", "the name of that graph, for a person to read; the import does not use it", string.Empty);
        internal static readonly DspJsonField<List<DspJsonValue>> KnobValues = Objects("knobValues", "at most one value for each exposed knob of the module", false, KnobValue);

        internal static readonly DspJsonObject Effect = new("effect", Type, Settings);
        internal static readonly DspJsonField<List<DspJsonValue>> Effects = Objects("effects", "the effects, in the order that the sound goes through them", false, Effect);

        internal static readonly DspJsonObject Junction = new("junction", NodeName, Type);
        internal static readonly DspJsonObject Source = new("source", NodeName, Type, Settings);
        internal static readonly DspJsonObject Chain = new("chain", NodeName, Type, Effects);
        internal static readonly DspJsonObject Module = new("module", NodeName, Type, ModuleId, ModuleName, KnobValues);

        internal static readonly DspJsonField<string> From = Text("from", "the \"name\" of the node that the edge starts at");
        internal static readonly DspJsonField<string> To = Text("to", "the \"name\" of the node that the edge ends at");
        internal static readonly DspJsonField<DspPortKind> AudioKind = EdgeKind(
            DspPortKind.Audio,
            "the edge sends the sound of a node with the \"outputKind\" \"audio\" to a chain, a junction, or a module with an \"inputNode\""
        );
        internal static readonly DspJsonField<DspPortKind> ControlKind = EdgeKind(
            DspPortKind.Control,
            "the edge moves a parameter of a source or a chain with the signal of a node with the \"outputKind\" \"control\""
        );
        internal static readonly DspJsonField<string> EdgeParameterKey = Text(
            "parameterKey",
            "the \"key\" of one of the \"parameters\" of the node that the edge ends at, or of an effect in that chain; only one edge can move each"
        );
        internal static readonly DspJsonField<float> Attenuator = Number("attenuator", "the parameter becomes \"offset\" plus the signal times this number", 1f);
        internal static readonly DspJsonField<float> Offset = Number("offset", "the parameter becomes this number plus the signal times \"attenuator\"", 0f);
        internal static readonly DspJsonField<int> TargetEffectIndex = Integer(
            "targetEffectIndex",
            "the place of the effect in the chain, from 0; -1 for a source, or when only one effect of the chain has the parameter",
            -1
        );
        internal static readonly DspJsonObject AudioEdge = new("audio edge", From, To, AudioKind);
        internal static readonly DspJsonObject ControlEdge = new("control edge", From, To, ControlKind, EdgeParameterKey, Attenuator, Offset, TargetEffectIndex);

        internal static readonly DspJsonField<string> NodePath = Text("nodePath", "the \"name\" of a node, or \"voice/filter\" for the node \"filter\" in the module \"voice\"");
        internal static readonly DspJsonField<string> ParameterKey = Text(
            "parameterKey",
            "the \"key\" of one of the \"parameters\" of that node; in a chain, after the place of the effect, as in \"0.frequencyHz\""
        );

        internal static readonly DspJsonField<string> KnobName = Text("name", "a name that is not blank and that no other exposed knob of the graph has");
        internal static readonly DspJsonField<float> DefaultValue = Number(
            "defaultValue",
            "where an editor or a vibe starts the knob; a module that gives no value keeps the value of the node"
        );
        internal static readonly DspJsonField<float> MinimumValue = Number("minimumValue", "the lowest value that a module can give the knob, at most \"defaultValue\"");
        internal static readonly DspJsonField<float> MaximumValue = Number("maximumValue", "the highest value that a module can give the knob, at least \"defaultValue\"");
        internal static readonly DspJsonObject ExposedKnob = new("exposed knob", KnobName, NodePath, ParameterKey, DefaultValue, MinimumValue, MaximumValue);

        internal static readonly DspJsonField<float> ParameterValue = Number("value", "the value that the parameter starts with, in place of the one in \"properties\"");
        internal static readonly DspJsonObject Parameter = new("parameter", NodePath, ParameterKey, ParameterValue);

        internal static readonly DspJsonField<int> Bars = Integer("bars", $"1 to {DspLoopLength.MaximumBars}, with a \"bpm\"; 0 when \"loopSeconds\" gives the length", 0);
        internal static readonly DspJsonField<int> BeatsPerBar = Integer("beatsPerBar", $"1 to {DspLoopLength.MaximumBeatsPerBar}, or 0 for {DspLoopLength.DefaultBeatsPerBar}", 0);
        internal static readonly DspJsonField<int> StepsPerBeat = Integer(
            "stepsPerBeat",
            $"1 to {DspLoopLength.MaximumStepsPerBeat}, or 0 for {DspLoopLength.DefaultStepsPerBeat}",
            0
        );
        internal static readonly DspJsonField<float> Bpm = Number(
            "bpm",
            FormattableString.Invariant($"{DspClock.MinimumBpm} to {DspClock.MaximumBpm} beats per minute, for \"bars\""),
            0f
        );
        internal static readonly DspJsonField<float> LoopSeconds = Number(
            "loopSeconds",
            FormattableString.Invariant($"{DspLoopLength.MinimumLoopSeconds} to {DspLoopLength.MaximumLoopSeconds} seconds, in place of \"bars\""),
            0f
        );
        internal static readonly DspJsonObject Loop = new("loop length", Bars, BeatsPerBar, StepsPerBeat, Bpm, LoopSeconds);

        internal static readonly DspJsonField<string> Format = Constant("format", "string", DspGraphJson.Format, DspJsonValue.FromString, TryReadText);
        internal static readonly DspJsonField<int> Version = Constant("version", "integer", DspGraphJson.CurrentVersion, DspJsonValue.FromInt, TryReadInteger);
        internal static readonly DspJsonField<string> GraphName = Text("name", "the name of the graph", "Graph");
        internal static readonly DspJsonField<string> InputNode = Text(
            "inputNode",
            "the \"name\" of the node, such as a chain, that takes the sound from outside; no audio edge can end at it, and a graph with a source can leave it out",
            string.Empty
        );
        internal static readonly DspJsonField<string> OutputNode = Text("outputNode", "the \"name\" of the node that the graph plays");
        internal static readonly DspJsonField<DspJsonValue> LoopLength = Object(
            "loopLength",
            "the length of the loop, for a graph that loops; with a module that loops, a multiple of its length",
            Loop
        );
        internal static readonly DspJsonField<List<DspJsonValue>> Nodes = Objects(
            "nodes",
            $"1 to {DspGraph.MaximumNodes} nodes, where a module counts as the nodes in it",
            true,
            Junction,
            Source,
            Chain,
            Module
        );
        internal static readonly DspJsonField<List<DspJsonValue>> Edges = Objects(
            "edges",
            $"at most {DspGraph.MaximumEdges} edges, with those in each module; no audio edge repeats another, and no edges make a circle",
            true,
            AudioEdge,
            ControlEdge
        );
        internal static readonly DspJsonField<List<DspJsonValue>> ExposedKnobs = Objects("exposedKnobs", "what another graph can set when it holds this one", false, ExposedKnob);
        internal static readonly DspJsonField<List<DspJsonValue>> Parameters = Objects("parameters", "what the parameters of the nodes start with", false, Parameter);
        internal static readonly DspJsonObject Document = new("document", Format, Version, GraphName, InputNode, OutputNode, LoopLength, Nodes, Edges, ExposedKnobs, Parameters);

        private static readonly DspJsonObject[] All = { Document, Junction, Source, Chain, Module, Effect, KnobValue, AudioEdge, ControlEdge, ExposedKnob, Parameter, Loop };

        /// <summary>Returns the object that a document holds for a node or an effect of this type.</summary>
        internal static DspJsonObject ObjectOf(DspNodeDescriptor descriptor)
        {
            if (descriptor.IsEffect)
            {
                return Effect;
            }

            switch (descriptor.TypeId)
            {
                case DspNodeRegistry.JunctionTypeId:
                    return Junction;
                case DspNodeRegistry.ChainTypeId:
                    return Chain;
                case DspNodeRegistry.ModuleTypeId:
                    return Module;
                default:
                    return Source;
            }
        }

        /// <summary>Lists every object for the specification.</summary>
        internal static DspJsonValue Describe()
        {
            DspJsonValue objects = DspJsonValue.Array();
            foreach (DspJsonObject item in All)
            {
                objects.Add(item.Describe());
            }

            return objects;
        }

        private static (string Key, DspJsonValue Value) Description(string description)
        {
            return ("description", DspJsonValue.FromString(description));
        }

        private static DspJsonField<string> Text(string key, string description)
        {
            return new(key, DspJsonKey.SchemaOf("string", Description(description)), "a non-empty string", TryReadText, DspJsonValue.FromString, true, string.Empty);
        }

        private static DspJsonField<string> Text(string key, string description, string initial)
        {
            return new(
                key,
                DspJsonKey.SchemaOf("string", Description(description)),
                "a string",
                (DspJsonValue value, out string text) =>
                {
                    text = value.StringValue;
                    return value.IsString;
                },
                DspJsonValue.FromString,
                false,
                initial
            );
        }

        private static DspJsonField<float> Number(string key, string description, float? initial = null)
        {
            return new(
                key,
                DspJsonKey.SchemaOf("number", Description(description)),
                "a finite number",
                (DspJsonValue value, out float number) => value.TryGetSingle(out number),
                DspJsonValue.FromFloat,
                !initial.HasValue,
                initial ?? 0f
            );
        }

        private static DspJsonField<int> Integer(string key, string description, int initial)
        {
            return new(key, DspJsonKey.SchemaOf("integer", Description(description)), "an integer", TryReadInteger, DspJsonValue.FromInt, false, initial);
        }

        /// <summary>
        /// Declares the kind of an audio edge, which a document can leave out, or of a control edge. Each of the two reads both
        /// names, because the kind is what tells the import which edge it has.
        /// </summary>
        private static DspJsonField<DspPortKind> EdgeKind(DspPortKind only, string description)
        {
            DspJsonValue names = DspJsonValue.Array();
            names.Add(WritePortKind(only));
            return new(
                "kind",
                DspJsonKey.SchemaOf("string", ("values", names), Description(description)),
                "\"audio\" or \"control\"",
                (DspJsonValue value, out DspPortKind kind) => DspJsonChoices<DspPortKind>.TryParse(value.StringValue, out kind),
                WritePortKind,
                only == DspPortKind.Control,
                only
            );
        }

        /// <summary>Declares a required key that takes one value.</summary>
        private static DspJsonField<T> Constant<T>(string key, string type, T only, Func<T, DspJsonValue> write, DspJsonField<T>.Reader tryRead)
            where T : IEquatable<T>
        {
            DspJsonValue values = DspJsonValue.Array();
            values.Add(write(only));
            return new(
                key,
                DspJsonKey.SchemaOf(type, ("values", values)),
                write(only).ToFormattedJson().TrimEnd(),
                (DspJsonValue value, out T result) => tryRead(value, out result) && result.Equals(only),
                write,
                true,
                only
            );
        }

        private static DspJsonField<DspJsonValue> Object(string key, string description, DspJsonObject kind = null)
        {
            DspJsonValue schema = DspJsonKey.SchemaOf("object", Description(description));
            if (kind != null)
            {
                schema.Set("objects", NamesOf(kind));
            }

            return new(
                key,
                schema,
                "an object",
                (DspJsonValue value, out DspJsonValue result) =>
                {
                    result = value;
                    return value.IsObject;
                },
                value => value,
                false,
                DspJsonValue.Object()
            );
        }

        private static DspJsonField<List<DspJsonValue>> Objects(string key, string description, bool isRequired, params DspJsonObject[] kinds)
        {
            return new(
                key,
                DspJsonKey.SchemaOf("array", ("items", DspJsonValue.FromString("object")), ("objects", NamesOf(kinds)), Description(description)),
                "an array of objects",
                (DspJsonValue value, out List<DspJsonValue> items) =>
                {
                    items = value.ArrayItems;
                    return value.IsArray;
                },
                DspJsonValue.Array,
                isRequired,
                new List<DspJsonValue>()
            );
        }

        private static DspJsonValue NamesOf(params DspJsonObject[] kinds)
        {
            DspJsonValue names = DspJsonValue.Array();
            foreach (DspJsonObject kind in kinds)
            {
                names.Add(DspJsonValue.FromString(kind.Name));
            }

            return names;
        }

        private static DspJsonValue WritePortKind(DspPortKind kind)
        {
            return DspJsonValue.FromString(DspNodeRegistry.FormatPortKind(kind));
        }

        private static bool TryReadText(DspJsonValue value, out string text)
        {
            text = value.StringValue;
            return !string.IsNullOrWhiteSpace(text);
        }

        private static bool TryReadInteger(DspJsonValue value, out int number)
        {
            return value.TryGetInt32(out number);
        }
    }
}
