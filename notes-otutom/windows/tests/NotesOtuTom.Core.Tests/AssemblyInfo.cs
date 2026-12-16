using Xunit;

// Integrační testy spouštějí skutečné enginy s TCP a časovými limity; souběh tříd
// na pomalém stroji (GitHub windows-latest, 2 jádra) způsoboval náhodné timeouty.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
