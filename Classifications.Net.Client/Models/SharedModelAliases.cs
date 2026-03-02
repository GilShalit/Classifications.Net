// Re-export analysis result types from Classifications.Net.Shared.Models.
// These types were previously duplicated in Classifications.Net.Client.Models.
// Global using aliases make them available project-wide without namespace changes.

global using DocumentAnalysis = Classifications.Net.Shared.Models.DocumentAnalysis;
global using CreationPlace = Classifications.Net.Shared.Models.CreationPlace;
global using AddressDetails = Classifications.Net.Shared.Models.AddressDetails;
global using Author = Classifications.Net.Shared.Models.Author;
global using AuthorName = Classifications.Net.Shared.Models.AuthorName;
global using AnalyzerResponse = Classifications.Net.Shared.Models.AnalyzerResponse;
global using DocumentResult = Classifications.Net.Shared.Models.DocumentResult;
global using DocumentError = Classifications.Net.Shared.Models.DocumentError;
global using AnalysisResultsExport = Classifications.Net.Shared.Models.AnalysisResultsExport;
global using DynamicAnalysis = Classifications.Net.Shared.Models.DynamicAnalysis;
global using JsonExportOptions = Classifications.Net.Shared.Models.JsonExportOptions;
global using UnescapedJsonElementConverter = Classifications.Net.Shared.Models.UnescapedJsonElementConverter;
