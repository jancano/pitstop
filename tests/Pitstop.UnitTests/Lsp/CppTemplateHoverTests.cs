using Pitstop.App.CSharp;

namespace Pitstop.UnitTests.Lsp;

public sealed class CppTemplateHoverTests
{
    [Fact]
    public void Names_effective_class_arguments_and_distinguishes_explicit_values()
    {
        const string definition = "template<class T, int N = 4> struct Buffer { T items[N]; };";
        CppTemplateHover.Instance instance = Hover("struct Buffer<int, 4>", "template <> struct Buffer<int, 4> {}");
        CppTemplateHover result = Match(instance, definition, "<int> items;");
        Assert.Equal("template<class T, int N = 4>", result.Declaration);
        Assert.Equal([new("T", "int", null), new("N", "4", "default")], result.Bindings);
        Assert.Null(Match(instance, definition, "<int, 4> items;").Bindings[1].Origin);
    }

    [Fact]
    public void Retains_concepts_and_only_labels_deduction_when_the_call_omits_template_arguments()
    {
        const string definition = "template<Addable T> T twice(T value) { return value + value; }";
        CppTemplateHover.Instance instance = Hover("function twice", "template <> unsigned long twice<unsigned long>(unsigned long value)");
        CppTemplateHover result = Match(instance, definition, "(Size{3})");
        Assert.Equal("template<Addable T>", result.Declaration);
        Assert.Equal(new("T", "unsigned long", "deduced"), Assert.Single(result.Bindings));
        Assert.Null(Assert.Single(Match(instance, definition, "<unsigned long>(3)").Bindings).Origin);
    }

    [Fact]
    public void Handles_clangds_pack_spelling_and_keeps_library_arguments_in_the_original_signature()
    {
        const string definition = "template<class _Tp, class... _Args, enable_if_t<!is_array<_Tp>::value, int> = 0>\n"
            + "[[__nodiscard__]] inline unique_ptr<_Tp> make_unique(_Args&&... __args) {";
        const string signature = "// In namespace std\ntemplate <>\ninline constexpr unique_ptr<int> make_unique<int, <int, double>, 0>(int &&__args, double &&__args)";
        CppTemplateHover result = Match(Hover("function make_unique", signature), definition, "<int>(1, 2.0)");
        Assert.Equal([new("_Tp", "int", null), new("_Args...", "[int, double]", null)], result.Bindings);
        Assert.Equal(signature, result.OriginalSignature);
        Assert.Contains("make_unique<int>(", result.DisplaySignature, StringComparison.Ordinal);
    }

    [Fact]
    public void Handles_template_template_parameters_and_does_not_assign_primary_names_to_specializations()
    {
        const string definition = "template<template<class> class C, class T> struct Wrapper { C<T> wrapped; };";
        CppTemplateHover result = Match(Hover("struct Wrapper<Box, int>", "template <> struct Wrapper<Box, int> {}"), definition, "<Box, int>");
        Assert.Equal([new("C", "Box", null), new("T", "int", null)], result.Bindings);
        CppTemplateHover.Instance box = Hover("struct Box<bool>", "template <> struct Box<bool> {}");
        CppTemplateHover explicitSpecialization = Match(box, "template<> struct Box<bool> {};", "<bool>");
        Assert.True(explicitSpecialization.ExplicitSpecialization);
        Assert.Empty(explicitSpecialization.Bindings);
        const string partial = "template<class T> struct Box<T*> {};";
        Assert.Null(CppTemplateHover.Match(box, partial, partial.IndexOf("Box", StringComparison.Ordinal), "<bool>", default, "example.cpp"));
    }

    private static CppTemplateHover.Instance Hover(string heading, string signature)
    {
        int space = heading.IndexOf(' ');
        return Assert.IsType<CppTemplateHover.Instance>(CppTemplateHover.ReadInstance(
            $"### {heading[..space]} `{heading[(space + 1)..]}`\n\n```cpp\n{signature}\n```"));
    }

    private static CppTemplateHover Match(CppTemplateHover.Instance instance, string definition, string afterUse) =>
        Assert.IsType<CppTemplateHover>(CppTemplateHover.Match(instance, definition, definition.IndexOf(instance.Name, StringComparison.Ordinal),
            afterUse, default, "example.cpp"));
}
