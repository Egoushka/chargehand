namespace Chargehand.Modules.Landing.Engine;

internal sealed partial class ProofToml
{
    private sealed class ParseState(ProofToml doc)
    {
        private bool _seenProof;
        private bool _seenExtra;
        private bool _seenNarrow;
        private bool _seenDispatchers;
        private readonly HashSet<string> _seenWorkflow = [];

        public ProofToml Doc { get; } = doc;

        public Dictionary<string, object>? Current { get; private set; }

        public string Target { get; private set; } = "";

        public void Open(bool array, string name, Parser parser)
        {
            switch (array, name)
            {
                case (true, "unit"):
                    Current = [];
                    Doc.Units.Add(Current);
                    Target = "unit";
                    break;
                case (true, "unit-set"):
                    Current = [];
                    Doc.UnitSets.Add(Current);
                    Target = "unit-set";
                    break;
                case (false, "proof") when !_seenProof:
                    _seenProof = true;
                    Current = Doc.Proof;
                    Target = "proof";
                    break;
                case (false, "proof.dispatchers") when !_seenDispatchers:
                    _seenDispatchers = true;
                    Current = Doc.Dispatchers;
                    Target = "proof.dispatchers";
                    break;
                case (false, "extra") when !_seenExtra:
                    _seenExtra = true;
                    Current = Doc.Extra;
                    Target = "extra";
                    break;
                case (false, "narrow") when !_seenNarrow:
                    _seenNarrow = true;
                    Current = Doc.Narrow;
                    Target = "narrow";
                    break;
                case (false, var table) when (table is "workflow.dropped" or "workflow.retire_blocked") && _seenWorkflow.Add(table):
                    Current = Doc.Workflow[table] = new Dictionary<string, object>(StringComparer.Ordinal);
                    Target = table;
                    break;
                default:
                    throw parser.Error($"unknown or repeated table [{name}]");
            }
        }
    }
}
