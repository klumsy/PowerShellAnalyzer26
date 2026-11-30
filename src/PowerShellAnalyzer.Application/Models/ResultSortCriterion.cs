namespace PowerShellAnalyzer.Application.Models;

public readonly record struct ResultSortCriterion(string Column, bool Descending = false);
