// Klasy testów E2E działają po kolei. Każda uruchamia własne API, Blazor i przeglądarkę,
// więc równoległy start zawyżałby pomiar czasu propagacji (KAN-326).
[assembly: CollectionBehavior(DisableTestParallelization = true)]
