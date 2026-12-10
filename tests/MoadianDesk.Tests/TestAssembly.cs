using Xunit;

// AccessControlContext intentionally models the single active desktop session.
// Tests that change this static session must not overlap tests using other contexts.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
