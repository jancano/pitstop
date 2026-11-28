# Pitstop — Phase 11.5: C++ Performance Insights

## 1. Context and mission

Pitstop is an independent, open-source, modules-first C and C++ IDE derived from Passenger.

Previous milestones established:

- Native-first project creation.
- Declarative project templates.
- Extensible language-standard catalog.
- Provider-neutral native project systems.
- First-class Xmake integration.
- clangd language intelligence.
- P1689 module dependency indexing.
- Module Explorer and Module Dependency Graph.
- Native Build and Run.
- Integrated LLDB debugging.
- Advanced native debugging.
- Xrepo package management.
- Advanced Module Intelligence.
- MCP integration.
- Consolidated Pitstop project identity.
- Preserved general-purpose IDE functionality.

Phase 11 introduced or investigated advanced C++ semantic analysis, including symbol ownership, public APIs, module visibility, re-exports, navigation and semantic refactoring.

Phase 11.5 must leverage that foundation to introduce a first-class C++ performance-awareness experience.

The conceptual inspiration is Heap Allocations Viewer for JetBrains Rider and ReSharper.

However, Pitstop must go beyond heap-allocation highlighting.

C++ developers should be able to understand the implicit operations and potential runtime costs associated with their code directly inside the editor.

The feature should make visible:

- Dynamic allocations.
- Hidden allocations.
- Potential reallocations.
- Storage duration.
- Copy semantics.
- Move semantics.
- Implicit construction.
- Temporary objects.
- Implicit conversions.
- Copy elision.
- Ownership transfer.
- Reference counting.
- Object lifetime.
- Potentially expensive library operations.

Pitstop remains implemented in C#, .NET and Avalonia.

Use LLVM and Clang for semantic analysis.

Do not implement a custom C++ parser.

---

## 2. Product philosophy

Performance Insights must educate and assist developers without turning the editor into a wall of warnings.

The objective is not to classify every allocation, copy or virtual function call as a problem.

A copy may be inexpensive.

A move may allocate memory.

An allocation may be intentional.

A local variable may never physically occupy stack memory.

A temporary object may be eliminated.

An operation may behave differently depending on its allocator, standard-library implementation, build configuration or runtime state.

The IDE must communicate these distinctions accurately.

Distinguish:

1. Language-level semantic operations.
2. Library-defined behavior.
3. Conditional runtime effects.
4. Compiler optimization opportunities.
5. Verified generated-code behavior.
6. Actual runtime observations.

Do not conflate static analysis with profiling.

Do not claim that a statically identified operation necessarily occurs in the final executable.

Do not present source-level allocation sites as measured allocation counts.

Performance Insights should be useful for:

- Native backend development.
- Low-latency applications.
- Systems programming.
- Game development.
- Audio processing.
- Embedded development.
- Performance-sensitive libraries.
- Developers learning modern C++.

---

## 3. Establish the actual baseline

Before making changes, read:

- AGENTS.md.
- CLAUDE.md.
- docs/architecture/cpp-language-intelligence.md.
- docs/architecture/module-intelligence.md.
- docs/architecture/advanced-module-intelligence.md.
- docs/architecture/native-project-system.md.
- docs/architecture/xmake-workspaces.md.
- docs/architecture/xrepo-package-management.md.
- docs/architecture/native-debugging.md.
- docs/architecture/advanced-native-debugging.md.
- Phase 11 implementation report.
- Existing editor, diagnostics and semantic-decoration documentation.

Inspect the actual working tree.

Preserve existing user changes.

Determine:

- Whether Phase 11 introduced a Clang-based semantic helper.
- Which AST information is already available.
- Which clangd extensions are supported.
- Which clang-tidy checks are available.
- How semantic snapshots are generated.
- How compilation contexts are selected.
- How unsaved buffers are analyzed.
- How module and package ownership is represented.
- How diagnostics, inlay hints and editor decorations are rendered.
- Which reusable profiling visualizations survived Phase 7.5.
- Which performance-related inspections already exist.

Reuse existing functionality.

Do not assume that every capability proposed in Phase 11 has been implemented.

Establish the current build, test and performance baseline.

---

## 4. Reference toolchain

Validate the actual installed toolchain.

The previously established reference profile is:

- Windows x64.
- Xmake/Xrepo 3.1.2.
- LLVM-MinGW 23.1.6.
- clangd 23.1.6.
- clang-scan-deps 23.1.6.
- libc++.
- C++23 and C++26.

Preserve the existing working compiler configuration.

Investigate the availability of:

- Clang.
- clangd.
- clang-tidy.
- Clang Static Analyzer.
- Clang AST libraries.
- Clang LibTooling.
- Clang LibASTMatchers.
- Relevant compiler optimization remarks.
- Existing Phase 11 semantic-analysis components.

Do not automatically install or replace the user's toolchain.

If additional LLVM development libraries are required to build a semantic helper, investigate their distribution and compatibility.

Do not assume that a compiler distribution contains the development libraries required to link LibTooling.

Document the exact supported toolchain and analyzer combination.

---

## 5. Performance-analysis architecture

Introduce a focused performance-analysis subsystem, tentatively named:

`Pitstop.Performance`

This name and project structure are illustrative.

Reuse the Phase 11 semantic-analysis infrastructure wherever possible.

Possible responsibilities include:

```text
Pitstop.Performance/
├── Analysis/
│   ├── PerformanceAnalyzer.cs
│   ├── SemanticFacts.cs
│   ├── EffectAnalysis.cs
│   └── AnalysisContext.cs
├── Models/
│   ├── PerformanceFinding.cs
│   ├── PerformanceEffect.cs
│   ├── EvidenceKind.cs
│   └── EffectCertainty.cs
├── Libraries/
│   ├── LibraryEffectCatalog.cs
│   └── StandardLibraryModels.cs
├── Snapshots/
│   ├── PerformanceSnapshot.cs
│   └── PerformanceCache.cs
└── Configuration/
    ├── InspectionCatalog.cs
    └── PerformanceSettings.cs
```

Do not create unnecessary projects or classes merely to match this proposal.

Keep the analysis model independent of Avalonia wherever practical.

### Evidence sources

Use appropriate information from:

- Clang AST.
- clangd.
- clang-tidy.
- Clang Static Analyzer.
- Verified control-flow analysis.
- Standard-library semantic models.
- Native project-system metadata.
- Module semantic metadata.
- Resolved package metadata.
- Optional compiler-generated optimization evidence.

Prefer verified structured compiler information.

Do not use regular expressions to infer C++ semantics.

Do not implement a second C++ semantic engine.

Do not duplicate an existing Phase 11 analyzer.

### Future extensibility

Design a narrow internal inspection-provider boundary where justified.

Future Plugin SDK work should be able to expose suitable inspection and library-model registration APIs.

Do not implement the complete Plugin SDK during Phase 11.5.

---

## 6. Semantic capability investigation

Before implementing editor presentation, establish reproducible semantic probes.

Investigate actual Clang support for identifying:

- Selected constructors.
- Selected assignment operators.
- Copy constructors.
- Move constructors.
- Copy assignment.
- Move assignment.
- Implicit conversions.
- Materialized temporaries.
- Temporary destruction.
- Object storage duration.
- Dynamic allocation expressions.
- Placement construction.
- Selected allocation functions.
- Function argument initialization.
- Lambda captures.
- Return-value initialization.
- NRVO candidates.
- Implicit move.
- Coroutine declarations.
- Virtual calls.
- Template instantiation context.
- Resolved standard-library declarations.

Relevant Clang AST APIs and nodes may include:

- CXXConstructExpr.
- CXXConstructorDecl.
- CXXNewExpr.
- CXXDeleteExpr.
- MaterializeTemporaryExpr.
- CXXBindTemporaryExpr.
- ImplicitCastExpr.
- CXXOperatorCallExpr.
- CXXMemberCallExpr.
- CallExpr.
- ReturnStmt.
- VarDecl.
- LambdaExpr.
- CoroutineBodyStmt.
- ASTContext.
- SourceManager.

These are investigation candidates.

Verify actual availability and semantics in the supported LLVM version.

Do not assume that the presence of an AST node proves a corresponding operation remains in generated machine code.

Capture representative structured analysis output.

Document which facts are reliably available.

---

## 7. Performance finding model

Represent each finding with appropriate structured information:

- Stable inspection identifier.
- Finding category.
- Human-readable title.
- Explanation.
- Source file.
- Source range.
- Associated expression.
- Semantic operation.
- Referenced type.
- Resolved declaration.
- Associated symbol identity.
- Owning function.
- Confirmed owning module.
- Target.
- Configuration.
- Toolchain profile.
- Evidence source.
- Effect certainty.
- Optimization status where available.
- Associated findings.
- Suggested actions where appropriate.
- Document version.
- Snapshot generation.

Do not require every field to be available for every finding.

Represent unknown information explicitly.

### Separate semantic certainty from runtime certainty

A finding may have a confirmed semantic operation but only a potential runtime effect.

For example:

- The move constructor is confirmed.
- The internal allocation behavior of that constructor is unknown.

Do not collapse these two facts into a single misleading label.

Useful evidence classifications include:

- Compiler-confirmed semantic fact.
- Library-contract fact.
- Conditional effect.
- Potential effect.
- Optimization opportunity.
- Generated-code observation.
- Runtime observation.
- Unknown.

Runtime observation is reserved for actual profiling or instrumentation.

Phase 11.5 is primarily static analysis.

---

## 8. Explicit dynamic allocations

Implement source-level highlighting for explicit dynamic-allocation operations.

Investigate and support:

- Scalar new.
- Array new.
- Nothrow new.
- Aligned allocation.
- malloc.
- calloc.
- realloc.
- aligned_alloc.
- Relevant platform-specific allocation functions where verified.
- Resolved custom allocation functions where a model exists.
- Standard allocator allocation operations.

Identify the actual resolved function or expression.

Do not match identifiers solely by their spelling.

A user-defined function named malloc is not necessarily the standard allocation function.

Distinguish:

- Allocation request.
- Object construction.
- Dynamic storage acquisition.
- Allocation failure behavior where known.
- Allocation elision or combination where applicable.
- Custom allocation mechanisms.

Do not claim an exact number of physical heap allocations unless supported by evidence.

Do not claim that an explicit allocation necessarily survives compiler optimization.

---

## 9. Placement new and custom allocation

Placement new requires special treatment.

For example:

```cpp
alignas(User) std::byte storage[sizeof(User)];

auto* user = new (storage) User{};
```

This constructs an object in supplied storage.

It must not be highlighted as an ordinary heap allocation merely because it contains the new keyword.

Distinguish:

- Standard non-allocating placement new.
- Custom placement allocation functions.
- Construction into existing storage.
- Allocation through a custom operator new.
- Unknown allocation behavior.

Investigate:

- Class-specific operator new.
- Class-specific operator delete.
- Custom allocators.
- Memory arenas.
- Object pools.
- Monotonic memory resources.
- std::pmr.
- Allocator-aware standard containers.

Do not equate allocator.allocate with a new operating-system heap allocation.

Explain the difference between requesting dynamic storage and obtaining fresh backing memory.

---

## 10. Hidden allocations

Hidden allocation detection is one of the primary objectives.

Implement library-aware inspections for verified operations such as:

- std::make_unique.
- std::make_shared.
- std::allocate_shared.
- Dynamic standard-container construction.
- Container growth.
- String construction.
- String concatenation.
- String append.
- String replacement.
- std::format.
- std::function construction.
- Type-erased callable storage.
- Allocator-aware operations.
- Coroutine frame allocation.

Classify each finding according to actual evidence.

Do not claim that every operation in this list always allocates.

### Standard-library examples

```cpp
auto user = std::make_unique<User>();

std::vector<int> values(100);

values.push_back(42);

auto message = std::format("Value: {}", value);

std::function<void()> callback = [data] {
    process(data);
};
```

Explain the potentially hidden behavior associated with each operation.

Consider:

- Small-string optimization.
- Small-buffer optimization.
- Container capacity.
- Existing storage.
- Allocator behavior.
- Runtime conditions.
- Library implementation.
- Selected overload.
- Object size.

Do not hard-code one universal small-string capacity.

Do not infer small-buffer behavior without evidence from the active implementation.

---

## 11. Container reallocation intelligence

Implement inspections for operations that may grow or replace container storage.

Investigate:

- vector.push_back.
- vector.emplace_back.
- vector.insert.
- vector.emplace.
- vector.resize.
- vector.reserve.
- vector.assign.
- vector.shrink_to_fit.
- String growth.
- Unordered-container rehashing.
- Other verified container operations.

Distinguish:

- Potential allocation.
- Potential reallocation.
- Potential element copying.
- Potential element movement.
- Iterator invalidation.
- Pointer invalidation.
- Reference invalidation.

Do not claim that push_back always reallocates.

If reliable local analysis can establish capacity-related facts, use them.

For example, investigate:

```cpp
std::vector<int> values;

values.reserve(100);

for (int i = 0; i < 100; ++i)
    values.push_back(i);
```

Do not suppress possible reallocation unless the analysis can establish that the relevant assumptions remain valid.

Account for intervening operations and control flow.

Distinguish library contracts from runtime measurements.

---

## 12. Storage duration and stack-awareness

Implement storage-duration inspection.

Distinguish:

- Automatic storage duration.
- Static storage duration.
- Thread storage duration.
- Dynamic storage duration.
- Subobject storage.
- Temporary object lifetime.
- Reference binding.
- Storage supplied externally.
- Unknown physical placement.

For example:

```cpp
int value = 42;

static int counter = 0;

thread_local int thread_value = 0;

std::array<int, 100> inline_values;

std::vector<int> dynamic_values(100);

auto user = std::make_unique<User>();
```

The analysis should distinguish the storage of the object from the storage of resources it owns.

A local std::vector object may have automatic storage duration while its elements reside in dynamically obtained storage.

A local std::unique_ptr object may have automatic storage duration while the managed object has dynamic storage duration.

Do not claim that every local variable physically exists on the stack.

Compiler optimization may:

- Place values in registers.
- Eliminate variables.
- Reuse storage.
- Inline functions.
- Scalar-replace objects.
- Eliminate allocations.

Use terminology such as:

- Automatic storage — typically stack or registers.
- Dynamic storage — allocator-managed.
- Static storage.
- Thread-local storage.

Only use confirmed physical placement when generated-code or runtime evidence establishes it.

---

## 13. Object storage visualization

Investigate useful visual presentation of storage relationships.

For suitable objects, provide explanations describing:

- Storage duration of the object.
- Inline members.
- Referenced objects.
- Dynamically managed resources.
- Ownership relationships.
- Known object size.
- Known alignment.
- Unknown or conditional storage.

Reuse Type Inspector infrastructure from Phase 9.5 where appropriate.

Use compiler-provided type information for sizeof, alignment and layout.

Distinguish:

- Size of the object itself.
- Size of dynamically managed resources.
- Capacity.
- Potential additional allocations.
- Unknown runtime memory consumption.

Do not present sizeof(std::vector) as the total memory consumed by its elements.

Do not present sizeof(std::string) as total string memory usage.

Do not estimate arbitrary dynamic resource sizes without sufficient evidence.

A conceptual storage diagram is optional.

The primary requirement is accurate editor annotations and explanations.

---

## 14. Copy semantics

Implement accurate semantic identification of copy operations.

Support:

- Copy construction.
- Copy assignment.
- Implicit copying.
- Copying into function parameters.
- Copying into return values where applicable.
- Copying captured lambda values.
- Copying container elements.
- Copying structured bindings where applicable.
- Copying during implicit conversion where relevant.
- Copying through templated calls.
- Object slicing.

Use the actual selected constructor or assignment operator.

Distinguish:

- Trivial copies.
- Non-trivial copies.
- Deep copies where verified.
- Shared ownership copies.
- Reference binding without copying.
- Elided operations.
- Unknown internal behavior.

Examples:

```cpp
std::string first = "Hello";

auto second = first;

void process(std::string value);

process(first);
```

The IDE should identify the actual copy operations.

Do not label all assignments as copies.

Do not label all pass-by-value parameters as expensive.

Do not imply that a non-trivial copy necessarily allocates.

Allow users to suppress trivial scalar and trivial aggregate copies by default.

---

## 15. Move semantics

Move-semantics visualization is a primary acceptance requirement.

Identify actual:

- Move construction.
- Move assignment.
- Implicit move.
- Move during return-value initialization.
- Move during argument initialization.
- Move during container insertion.
- Move during container relocation where established.
- Move of ownership-bearing objects.
- Perfect-forwarding behavior where resolved.

Do not classify an operation as a move merely because std::move appears in source code.

std::move is a cast that makes an expression eligible for certain move operations.

The actual operation depends on overload resolution and type semantics.

### Required examples

```cpp
std::string first = "Hello";

auto copied = first;

auto moved = std::move(first);

const std::string constant = "World";

auto copied_again = std::move(constant);
```

Expected semantic findings:

- copied: copy construction.
- moved: move construction.
- copied_again: copy construction if the selected overload is the copy constructor.

Additional required example:

```cpp
void inspect(const std::string& value);

inspect(std::move(first));
```

Expected finding:

- Rvalue cast.
- Reference binding.
- No move construction at this call site.

Also test:

```cpp
void inspect(std::string&& value);

inspect(std::move(first));
```

Binding an rvalue reference does not itself establish that the function consumes or moves the object.

Do not claim ownership transfer without appropriate evidence.

---

## 16. Ineffective and pessimizing moves

Implement or reuse reliable inspections for:

- std::move on const-qualified objects.
- std::move when the selected operation remains a copy.
- std::move passed to a const reference.
- Unnecessary std::move on trivial values.
- Pessimizing std::move in return expressions.
- Moves that prevent NRVO eligibility.
- Missed implicit moves.
- Unnecessary copies where a safe alternative exists.

Investigate existing compiler warnings and clang-tidy checks, including:

- performance-move-const-arg.
- performance-no-automatic-move.
- performance-unnecessary-copy-initialization.
- performance-unnecessary-value-param.
- Relevant pessimizing-move diagnostics.
- Relevant redundant-move diagnostics.

Verify check availability in the installed version.

Reuse existing checks where appropriate.

Do not duplicate diagnostics from clangd or clang-tidy.

Quick fixes must preserve semantics.

Do not assume that a user-defined move constructor and copy constructor have identical observable behavior.

Do not suggest std::move automatically when doing so could change ownership or invalidate subsequent use.

---

## 17. Copy elision, RVO and NRVO

Implement accurate return-value construction inspection.

Distinguish:

- Guaranteed direct construction under applicable language rules.
- Optional copy elision.
- NRVO eligibility.
- Implicit move when elision is not performed.
- Actual selected fallback copy or move.
- Pessimizing explicit moves.
- Generated-code-confirmed behavior where separately verified.

### Required examples

```cpp
User create_user()
{
    return User{"Alex"};
}
```

For applicable C++17-and-later semantics, identify direct construction without an intermediate copy or move constructor.

```cpp
User create_user()
{
    User user{"Alex"};
    return user;
}
```

Identify NRVO eligibility where the language rules permit it.

Do not claim NRVO actually occurred solely from source-level eligibility.

```cpp
User create_user()
{
    User user{"Alex"};
    return std::move(user);
}
```

Identify the loss of NRVO eligibility where applicable and report the actual selected operation.

Respect the active language standard.

Investigate relevant differences between C++17, C++20, C++23 and C++26.

Do not hard-code one interpretation of implicit move across all standards.

---

## 18. Temporary objects and implicit conversions

Identify potentially significant temporary objects.

Examples include:

```cpp
void process(const std::string& name);

process("Alexander");
```

```cpp
auto result = first + second + third;
```

```cpp
std::string text = get_value();
```

Investigate:

- Implicit converting constructors.
- Temporary materialization.
- Reference binding.
- Lifetime extension.
- User-defined conversions.
- Conversion chains.
- Temporary destruction.
- Operator-generated temporaries.
- Temporary containers.
- Temporary strings.
- Initializer-list backing storage.

Distinguish actual temporary materialization from direct construction.

Do not mark every prvalue as a separately materialized temporary.

Highlight non-trivial operations by default.

Keep trivial implicit conversions available as an optional inspection category.

Explain potential hidden allocations associated with temporary construction only where supported by evidence.

---

## 19. Function arguments and parameter passing

Provide inspections for potentially hidden costs at call sites.

Investigate:

- Pass by value.
- Pass by lvalue reference.
- Pass by const reference.
- Pass by rvalue reference.
- Pointer passing.
- Implicit argument conversion.
- Copy construction of parameters.
- Move construction of parameters.
- Direct parameter construction.
- Perfect forwarding.

Display the actual behavior of the selected overload.

Consider:

```cpp
void consume(User value);
void inspect(const User& value);

User user;

consume(user);

consume(std::move(user));

inspect(user);
```

Expected distinctions:

- Copy into parameter.
- Move into parameter.
- Reference binding.

Do not infer that a function taking a reference cannot allocate internally.

Do not automatically change public function signatures.

Changing a parameter from value to reference may affect semantics, ownership, lifetime, overload resolution and ABI.

Provide conservative suggestions only where appropriate.

---

## 20. Lambda captures and type erasure

Investigate hidden operations associated with:

- Capture by value.
- Capture by reference.
- Init captures.
- Move captures.
- Capturing this.
- Capturing *this.
- Closure construction.
- Closure copying.
- Closure movement.
- std::function.
- std::move_only_function where available.
- Other verified type-erasure mechanisms.

Examples:

```cpp
auto callback = [data] {
    process(data);
};
```

```cpp
auto callback = [data = std::move(data)] {
    process(data);
};
```

Distinguish the actual initialization of captured objects.

Do not claim that every lambda allocates.

A lambda closure may be stored directly.

Wrapping a callable in a type-erased container may introduce dynamic allocation depending on the implementation and callable properties.

Represent those conditions explicitly.

---

## 21. Ownership and smart pointers

Implement useful ownership-related inspection categories.

Investigate:

- std::unique_ptr creation.
- std::unique_ptr movement.
- Ownership release.
- Ownership reset.
- std::shared_ptr creation.
- Shared ownership copying.
- Shared ownership movement.
- Control-block allocation.
- Reference-counting operations.
- Weak ownership.
- Custom deleters.
- Allocator-aware shared ownership.

Distinguish:

- Object allocation.
- Control-block allocation.
- Combined allocation where supported or observed.
- Ownership transfer.
- Shared ownership acquisition.
- Shared ownership release.
- Potential synchronization overhead.

Do not claim an exact number of allocations for every make_shared or allocate_shared call without sufficient implementation evidence.

Do not claim every shared_ptr copy necessarily executes a particular atomic machine instruction.

Do not infer ownership from raw-pointer syntax alone.

Use conservative semantic and library-contract information.

---

## 22. Lifetime and RAII

Investigate source-level lifetime visualization.

Support appropriate annotations for:

- Object construction.
- Scope-exit destruction.
- Temporary destruction.
- Lifetime extension.
- Explicit destruction.
- Resource release through verified RAII types.
- Dynamic deallocation.
- Ownership reset.
- Conditional destruction.

Distinguish automatic destruction from memory deallocation.

Destroying an object does not necessarily release heap memory.

Deleting a dynamically allocated object may involve both destruction and deallocation.

Do not claim every destructor has a significant cost.

Offer optional scope-exit hints.

Keep lifetime annotations disabled by default where they would create excessive editor noise.

Do not implement a complete ownership type system.

---

## 23. Use-after-move and related inspections

Reuse existing verified analysis for potential use-after-move.

Investigate:

- bugprone-use-after-move.
- Reinitialization after move.
- Conditional moves.
- Branch-sensitive behavior.
- Moved-from standard-library objects.
- Custom moved-from states.
- Null smart pointers after movement.
- Multiple moves from the same object.

A moved-from object is not universally invalid.

Many moved-from standard-library objects remain valid but have an unspecified state.

Some types provide stronger guarantees.

Do not classify every subsequent use as undefined behavior.

Distinguish:

- Potential misuse.
- Confirmed invalid operation.
- Valid reinitialization.
- Valid destruction.
- Operations permitted by the type's documented moved-from state.

Explain the analysis limitations.

If an existing clang-tidy check intentionally assumes that an rvalue cast may cause a move, preserve that warning's conservative interpretation.

Do not use such an assumption to label a move operation as compiler-confirmed.

---

## 24. Coroutine allocation and lifetime

Investigate C++ coroutine behavior.

Where verified, identify:

- Coroutine functions.
- Coroutine frame allocation requirements.
- Potential dynamic frame storage.
- Custom promise allocation functions.
- Coroutine allocation elision opportunities.
- Objects whose lifetimes extend across suspension.
- Potential temporary objects.
- Destruction of coroutine state.

Do not claim that every coroutine allocates on the heap.

Frame allocation may be optimized away or supplied through custom mechanisms.

Do not claim exact coroutine frame sizes unless reliable compiler-generated information exists.

Coroutine-specific performance analysis may remain partially supported.

Document concrete limitations.

---

## 25. Additional potentially expensive operations

Investigate optional inspections for:

- Virtual dispatch.
- Object slicing.
- Dynamic casts.
- Potential reference-count synchronization.
- Large non-trivial copies.
- Expensive implicit conversions.
- Range-for copying.
- Structured-binding copying.
- Accidental container copying.
- Temporary callable construction.
- Repeated allocation sites inside loops.
- Potential iterator or reference invalidation.

Do not classify virtual calls as a confirmed runtime indirect branch when devirtualization may occur.

Do not label dynamic casts as universally expensive.

Do not claim loop execution counts or total cost without runtime evidence.

Treat these inspections as configurable informational findings.

They must not block the primary allocation, copy, move and storage-duration functionality.

---

## 26. Library effect models

Introduce a maintainable library-effect catalog.

Use versioned structured data where appropriate.

Possible information includes:

- Library identity.
- Library version range.
- Resolved declaration identity.
- Function or constructor signature.
- Effect category.
- Conditional behavior.
- Required context.
- Evidence source.
- Explanation.
- Known limitations.

Illustrative model:

```json
{
  "schemaVersion": 1,
  "id": "std.vector.push_back",
  "library": "c++-standard-library",
  "match": {
    "ownerType": "std::vector",
    "member": "push_back"
  },
  "effects": [
    {
      "kind": "potential-reallocation",
      "certainty": "conditional",
      "condition": "Capacity is insufficient for the new size"
    },
    {
      "kind": "potential-element-relocation",
      "certainty": "conditional",
      "condition": "Reallocation occurs"
    }
  ]
}
```

This is illustrative, not a mandatory schema.

Production matching must use resolved declaration and type information.

Account for overloads, template instantiations, standard-library inline namespaces and allocator types.

Do not infer behavior through naive string matching.

### Custom library models

Where appropriate, support local declarative effect definitions for user libraries.

For example:

```json
{
  "schemaVersion": 1,
  "id": "app.allocate-buffer",
  "match": {
    "qualifiedFunction": "app::memory::allocate_buffer"
  },
  "effects": [
    {
      "kind": "dynamic-allocation",
      "certainty": "declared"
    }
  ]
}
```

Distinguish user-declared behavior from compiler-confirmed behavior.

Do not execute arbitrary scripts from model files.

Validate schemas.

Bound model complexity.

Do not introduce a general-purpose analysis scripting language.

Future Plugin SDK work may expand the model-provider architecture.

---

## 27. Interprocedural analysis

Investigate conservative propagation of allocation and ownership effects through function calls.

Example:

```cpp
std::unique_ptr<User> create_user()
{
    return std::make_unique<User>();
}

auto user = create_user();
```

Where reliable, identify that the call to create_user may invoke an allocation.

Investigate:

- Direct calls with available definitions.
- Inline functions.
- Template instantiations.
- Module-exported functions.
- Cross-module calls.
- Package functions with available source.
- Conditional allocation.
- Recursive call graphs.
- Indirect calls.
- Virtual calls.

Use bounded analysis depth.

Preserve uncertainty for unavailable definitions and unresolved callees.

Do not infer that a function never allocates simply because its body is unavailable.

Do not present an allocation as unconditional if it occurs only on some execution paths.

Allow navigating from a hidden allocation finding to the underlying known allocation site.

This is an important extension, but exhaustive whole-program analysis is not required.

---

## 28. Editor visual presentation

The primary interaction should resemble the unobtrusive experience of Heap Allocations Viewer.

Reuse existing Pitstop editor-decoration infrastructure.

Implement configurable presentation modes:

- Subtle underline.
- Dotted underline.
- Inlay hints.
- Gutter indicators where appropriate.
- Tooltip-only presentation.
- On-demand presentation.
- Disabled.

Do not add a new incompatible editor-rendering engine.

### Suggested visual categories

Use theme-aware semantic tokens for:

| Category | Suggested visual identity |
|---|---|
| Explicit dynamic allocation | Amber |
| Hidden allocation | Amber |
| Potential allocation | Subtle amber dotted underline |
| Reallocation | Amber |
| Non-trivial copy | Muted red or coral |
| Move | Muted green or teal |
| Ineffective move | Warning |
| Automatic storage | Muted blue |
| Copy elision | Muted violet |
| Temporary object | Neutral violet |
| Lifetime and ownership | Muted neutral or teal |

These are design directions, not hard-coded color values.

Use the established theme system.

Ensure accessibility in light and dark themes.

Do not rely on color alone to communicate meaning.

Do not use red error squiggles for ordinary copy operations.

Moves and copies are semantic facts, not inherently warnings or errors.

### Decoration behavior

Highlight the smallest meaningful source range.

Handle overlapping findings.

A single expression may involve several effects.

For example:

```cpp
values.push_back(user);
```

may involve:

- Copy construction.
- Potential allocation.
- Potential relocation of existing elements.

Aggregate related findings rather than drawing several unreadable overlapping decorations.

Preserve existing:

- Syntax highlighting.
- Semantic highlighting.
- Diagnostics.
- Debugger markers.
- Breakpoints.
- Search highlights.
- Selection.
- Inlay hints.

Do not obscure source text.

---

## 29. Performance tooltips

Provide meaningful tooltips when hovering over an annotated expression.

A tooltip should explain:

- What semantic operation was selected.
- Which constructor, operator or function is involved.
- Why the operation was classified.
- Whether allocation is confirmed, conditional or unknown.
- Relevant library or compiler behavior.
- Relevant optimization opportunities.
- Active compilation context.
- Navigation to the underlying declaration where available.
- Available quick fixes.

Example:

```text
Copy construction

std::basic_string<char>::basic_string(const basic_string&)

The selected constructor copies the source string.

Potential allocation:
The destination may require dynamically allocated character storage.

Allocation behavior depends on string length and the active
standard-library implementation.
```

Example:

```text
Ineffective move

std::move produces a const rvalue.

The selected constructor is a copy constructor.
No move constructor was selected.
```

Example:

```text
Automatic storage duration

The object has automatic storage duration.

Physical placement may be the stack, registers or optimized away.
The object's dynamically managed resources are separate.
```

Keep explanations concise by default.

Allow expanding additional technical details where useful.

Do not display unexplained implementation-specific jargon to ordinary users.

---

## 30. Inline hints

Implement optional short inline labels.

Examples include:

- copy
- move
- direct construction
- NRVO candidate
- temporary
- dynamic allocation
- may allocate
- may reallocate
- automatic storage
- static storage
- thread-local
- ownership transfer
- shared ownership copy

Only show labels supported by the actual analysis.

Allow independent configuration of categories.

Use compact, muted typography consistent with existing inlay hints.

Do not modify editor text.

Do not add hints to every trivial expression.

Keep the default presentation restrained.

When several effects apply to one expression, prefer a compact combined summary.

---

## 31. Performance Insights settings

Introduce an integrated settings section:

`Settings → Editor → Performance Insights`

Allow independent configuration of:

- Explicit dynamic allocations.
- Hidden allocations.
- Potential allocations.
- Potential reallocations.
- Non-trivial copies.
- Trivial copies.
- Move constructions.
- Move assignments.
- Ineffective moves.
- Implicit move.
- Copy elision.
- NRVO opportunities.
- Automatic storage.
- Static storage.
- Thread-local storage.
- Temporary objects.
- Implicit conversions.
- Lambda captures.
- Ownership transfers.
- Shared ownership operations.
- Destructor calls.
- Virtual dispatch.
- Coroutine frames.
- Lifetime-related inspections.

Generate the settings UI from inspection metadata where practical.

Do not hard-code a separate settings control implementation for every future inspection.

Use stable inspection identifiers.

Support:

- Enable all.
- Disable all.
- Restore defaults.
- Search.
- Category filtering.
- Presentation selection.
- Severity or importance selection where appropriate.

### Suggested defaults

Enable a restrained initial set:

- Explicit dynamic allocations.
- Hidden allocations.
- Potential reallocations.
- Non-trivial copies.
- Move constructions.
- Ineffective moves.
- Copy elision opportunities.

Disable noisier categories by default:

- Trivial copies.
- Every automatic-storage variable.
- Every destructor call.
- Every implicit scalar conversion.
- Every reference binding.

Evaluate defaults through actual editor screenshots and realistic projects.

Preserve settings across IDE restarts.

---

## 32. On-demand performance overlay

Provide an on-demand editor mode.

Allow users to temporarily reveal Performance Insights for the active editor.

Possible interactions include:

- Toolbar toggle.
- Command palette action.
- Keyboard shortcut.
- Hold-to-show performance overlay if compatible with existing keymap infrastructure.

The user should be able to inspect all relevant effects without permanently increasing editor density.

Do not introduce conflicting shortcuts.

Respect existing Vim mode and keymap configuration.

Keep normal editing behavior unchanged.

---

## 33. Performance Explorer

Implement a dedicated Performance Explorer or integrate an equivalent view into existing inspection infrastructure.

Provide a searchable list of findings.

Support grouping by:

- File.
- Function.
- Target.
- Named module.
- Partition.
- Package.
- Finding category.
- Evidence certainty.

Display appropriate counts:

- Explicit allocation sites.
- Potential allocation sites.
- Potential reallocation sites.
- Non-trivial copy sites.
- Move sites.
- Ineffective move sites.
- Temporary object sites.
- Ownership-related findings.

Counts must represent analyzed source locations or semantic findings.

They must not be presented as actual runtime operation counts.

Do not claim that a function allocates 100 times merely because 100 potential allocation sites are indexed.

Provide:

- Search.
- Filtering.
- Sorting.
- Navigation to source.
- Navigation to underlying semantic declarations.
- Context inspection.
- Refresh.
- Progress.
- Cancellation.
- Stale-result indicators.
- Scope selection.

Support analyzing:

- Active file.
- Selected files.
- Active target.
- Selected module.
- Workspace.

Workspace-wide analysis should be explicitly requested or carefully scheduled.

Do not run expensive full-project analysis after every keystroke.

Reuse virtualized tree and list controls.

---

## 34. Module-aware performance intelligence

Modules-first remains Pitstop's defining philosophy.

Integrate Performance Insights with the semantic module model from Phase 11.

Where ownership is confirmed, associate findings with:

- Named modules.
- Interface partitions.
- Internal partitions.
- Implementation units.
- Exported functions.
- Internal functions.
- Re-exported APIs.
- Native targets.
- External packages.

Allow inspecting the static performance findings associated with a module.

For example:

```text
app.networking.http
  Public API
    HttpServer::start
      Potential dynamic allocation

    Request::body
      Non-trivial copy

  Implementation
    create_connection
      Dynamic allocation request
```

Use actual source ownership and semantic information.

Do not infer module ownership solely from filenames or namespaces.

Do not confuse the module's implementation costs with the costs incurred by every consumer.

Do not claim that all exported functions execute every allocation site in their owning module.

Allow navigating from Module API Explorer to relevant performance findings.

Preserve ambiguity when module ownership is unavailable.

---

## 35. Xrepo integration

Use Phase 10 package information to identify external library contexts where appropriate.

Investigate library-aware models for:

- libc++.
- Other validated standard-library implementations.
- fmt.
- spdlog.
- nlohmann_json.
- Other libraries where verified effect models are useful.

Do not make third-party library-specific models a mandatory requirement for the initial milestone.

Use actual package identity and version information.

Do not assume a package behaves identically across versions or configurations.

Distinguish:

- Standard-library guarantees.
- Implementation-specific behavior.
- Third-party library contracts.
- User-declared effects.
- Unknown behavior.

Do not download or install packages automatically to analyze a function.

Do not modify installed package files.

Where package source is unavailable, preserve uncertainty.

---

## 36. Performance-sensitive scopes

Investigate a lightweight mechanism for marking functions, modules or targets as performance-sensitive.

Potential use cases include:

- Real-time audio callbacks.
- Game update loops.
- Network request hot paths.
- Embedded control loops.
- Low-latency processing.

Allow configuring stricter inspection preferences for selected scopes where appropriate.

Examples:

- Highlight potential allocations.
- Highlight non-trivial copies.
- Highlight unexpected ownership operations.
- Highlight potentially expensive temporary objects.

Do not call these guarantees.

An absence of findings does not prove a function is allocation-free, lock-free or suitable for real-time execution.

If implemented, prefer declarative configuration and existing project settings.

Do not introduce a complex policy language during this phase.

This functionality is optional.

---

## 37. Quick fixes and performance suggestions

Reuse existing editor code-action infrastructure.

Offer conservative quick fixes where verified.

Potential examples:

- Remove redundant std::move.
- Remove a verified pessimizing move.
- Replace an unnecessary copy with a reference where semantics permit.
- Use an appropriate move when ownership and subsequent usage permit.
- Avoid a verified unnecessary temporary.
- Adjust an unnecessary by-value parameter where safe.
- Replace a confirmed accidental range-loop copy with a reference.

Do not implement speculative automatic optimizations.

Do not automatically:

- Insert std::move everywhere.
- Replace shared_ptr with unique_ptr.
- Replace values with references.
- Replace strings with string_view.
- Change allocation strategies.
- Insert reserve with guessed capacity.
- Change public APIs.
- Change ownership semantics.
- Change ABI.
- Rewrite large sections of user code.

A reference-based alternative may introduce lifetime problems.

A move-based alternative may invalidate subsequent usage.

A string_view-based alternative may introduce dangling references.

Suggestions must explain relevant semantic consequences.

Use explicit previews for broad changes.

Preserve existing document-version checks.

---

## 38. Compile-context correctness

Performance findings must correspond to the active compilation context.

Account for:

- Target.
- Configuration.
- Language standard.
- Compiler version.
- Standard-library implementation.
- Architecture.
- ABI.
- Preprocessor definitions.
- Include paths.
- Module dependencies.
- Package versions.
- Allocator types.
- Generated sources.

A single source file may behave differently when compiled for several targets.

Reuse Phase 11 interactive compilation-context selection.

Do not publish findings from one target or configuration as if they belonged to another.

Invalidate relevant findings after:

- Context switches.
- Package changes.
- Toolchain changes.
- Compilation-command changes.
- Module changes.
- Header changes.

Preserve authoritative Xmake compilation databases.

Do not overwrite user-owned compilation databases.

---

## 39. Unsaved-buffer analysis

Reuse Phase 11 semantic snapshot and unsaved-buffer infrastructure.

Performance Insights should analyze the current editor version where supported.

Do not silently analyze an older on-disk version and underline unrelated locations in the current document.

Associate findings with document versions.

When the analysis cannot process unsaved content reliably:

- Preserve the last successful snapshot as historical where appropriate.
- Clear obsolete editor decorations.
- Display a stale or pending state.
- Explain the limitation.

Never silently save user documents to run the analyzer.

Do not overwrite Xmake-generated BMIs.

Do not trigger ordinary project builds while the user types.

Use private semantic artifacts where necessary and already supported by the established architecture.

---

## 40. Source ranges, macros and templates

Use actual compiler source locations.

Handle:

- UTF-8 source files.
- Unicode identifiers where supported.
- Macro expansions.
- Macro spelling locations.
- Macro expansion locations.
- Template definitions.
- Template instantiations.
- Generated sources.
- Included headers.
- Module interfaces.
- Module partitions.

Do not place annotations using naive string searches.

Prefer meaningful user-visible call sites.

Avoid reporting the same template finding hundreds of times for equivalent instantiations.

Where different instantiations have different behavior, preserve the relevant distinctions.

Do not apply edits to a macro expansion location as if it were an ordinary editable source range.

Handle read-only external sources appropriately.

---

## 41. Analysis lifecycle and responsiveness

Performance Insights must remain responsive.

Use:

- Background analysis.
- Debounced editor updates.
- Cancellation.
- Generation-aware snapshots.
- Bounded concurrency.
- Incremental invalidation where reliable.
- Lazy analysis of expensive scopes.
- Result caching.
- Request prioritization.

Prioritize:

1. Visible editor.
2. Active document.
3. Open documents.
4. Explicitly requested module or target analysis.
5. Workspace-wide analysis.

Do not run a complete Clang frontend invocation for every visible character change.

Investigate reuse of Phase 11 semantic analysis passes.

Where several inspections need the same AST, reuse the analysis result rather than parsing the translation unit separately for every category.

Do not cache stale semantic results merely because a source file has not changed.

Account for relevant dependency and compilation-context changes.

Reject obsolete asynchronous results.

Do not block the Avalonia UI thread.

---

## 42. Analyzer implementation and distribution

If Phase 11 already provides a native semantic helper, extend it where appropriate.

If additional functionality is required, evaluate:

- Existing clangd information.
- Existing clang-tidy output.
- Structured Clang AST analysis.
- Clang LibTooling.
- Clang LibASTMatchers.
- Other verified LLVM interfaces.

Prefer the smallest maintainable architecture.

A native analyzer helper should:

- Run out of process where practical.
- Use a versioned structured protocol.
- Consume actual compilation contexts.
- Support cancellation.
- Bound output.
- Bound resource usage.
- Handle crashes.
- Preserve document versions.
- Respect workspace trust.
- Avoid modifying project files.
- Avoid producing ordinary project build artifacts.

Do not require a complete LLVM SDK installation for every Pitstop user without reviewing the distribution strategy.

Investigate whether the analyzer can be distributed as an independent versioned helper.

Document required runtime dependencies and LLVM compatibility.

Do not load arbitrary compiler plugins or analyzer extensions from untrusted projects.

Do not fork or modify LLVM during this phase without a separate architectural decision.

---

## 43. Integration with existing diagnostics

Performance Insights must coexist with:

- clangd diagnostics.
- clang-tidy diagnostics.
- Compiler diagnostics.
- Problems.
- Module architectural inspections.
- Debugger decorations.
- Existing editor inspections.

Distinguish:

- Compiler error.
- Compiler warning.
- Potential correctness issue.
- Performance suggestion.
- Informational semantic annotation.

Do not represent ordinary moves or allocations as compiler warnings.

Avoid duplicate findings when clang-tidy already reports the same issue.

Reuse shared diagnostic identities where practical.

Performance Insights should not flood the Problems tool window with informational annotations.

Provide explicit filtering or a separate performance-focused presentation.

---

## 44. Future runtime profiling integration

Phase 13 will introduce or expand native profiling and build intelligence.

Preserve an architectural path for correlating:

- Static allocation sites.
- Actual runtime allocations.
- Allocation stack traces.
- Actual allocated bytes.
- Allocation frequency.
- Peak memory usage.
- CPU profiling samples.
- Hot functions.
- Runtime execution counts.
- Module and target information.

Keep static and dynamic information separate.

A future runtime profiler may establish that:

- A possible allocation never occurred in a captured workload.
- A conditional allocation occurred frequently.
- An apparently inexpensive function became a hotspot.
- A source-level allocation was optimized away.

Do not implement runtime instrumentation or heap profiling in Phase 11.5.

Do not automatically modify compiler flags to enable instrumentation.

Do not insert allocation hooks into the user's program.

Do not implement sanitizers during this phase.

---

## 45. MCP integration

Extend the existing MCP infrastructure.

Expose suitable read-only performance-analysis operations.

Potential operations include:

- List performance inspection categories.
- Inspect performance findings for a source file.
- Inspect an expression's semantic operations.
- Inspect allocation sites.
- Inspect copy operations.
- Inspect move operations.
- Inspect storage duration.
- Inspect potential hidden allocations.
- Inspect module performance findings.
- Inspect target performance findings.
- Retrieve evidence and confidence information.
- Inspect analyzer limitations.

Reuse the same analysis snapshots as the IDE.

Do not implement a separate analysis engine for agents.

Bound result sizes.

Support filtering by:

- File.
- Function.
- Module.
- Target.
- Category.
- Evidence certainty.

Clearly distinguish static findings from runtime observations.

Any operation that applies a source edit must use existing authorization and document-version checks.

Do not expose unrestricted analyzer command execution.

Do not execute builds through read-only inspection operations.

Verify the implemented MCP interface through an actual client connection.

---

## 46. Workspace trust and security

Preserve existing workspace-trust guarantees.

Do not execute project-controlled scripts or arbitrary commands before trust is established.

Control semantic-analysis invocations.

Investigate and prevent unintended execution through:

- Compiler plugins.
- Project-controlled clang configuration.
- Arbitrary analyzer extensions.
- Custom compiler-driver execution.
- Package build scripts.
- External tool configuration.

Do not introduce remote source-code analysis services.

Keep semantic analysis local.

Treat compiler output and project metadata as untrusted data.

Bound analysis memory, CPU usage and output sizes.

Use safe process arguments.

Preserve child-process ownership.

Cancel obsolete background work when:

- Closing a workspace.
- Switching workspaces.
- Revoking trust.
- Changing compilation contexts.
- Shutting down Pitstop.

Do not disclose source code, private symbols, credentials or unnecessary paths through telemetry or logs.

---

## 47. Deterministic unit tests

Add deterministic tests covering:

- Inspection metadata.
- Finding categorization.
- Evidence certainty.
- Source ranges.
- Document versions.
- Copy-construction classification.
- Move-construction classification.
- Copy assignment.
- Move assignment.
- Reference binding.
- Ineffective moves.
- Implicit moves.
- Guaranteed direct construction.
- NRVO eligibility.
- Explicit allocations.
- Placement construction.
- Potential allocations.
- Custom allocator models.
- Container reallocation conditions.
- Storage duration.
- Temporary materialization.
- Lambda captures.
- Ownership effects.
- Reference-counting effects.
- Library-model validation.
- Library-model matching.
- User-declared effects.
- Multiple findings on one expression.
- Decoration aggregation.
- Theme configuration.
- Inspection filtering.
- Cancellation.
- Cache invalidation.
- Obsolete result rejection.
- Compilation-context isolation.
- Workspace trust.
- MCP permissions.

Use captured compiler results and deterministic fake services where appropriate.

Do not require network access for ordinary unit tests.

---

## 48. Real C++ semantic fixtures

Create focused, reproducible native fixtures.

### Allocation fixtures

Include:

- Scalar new.
- Array new.
- Nothrow new.
- Placement new.
- Custom operator new.
- malloc.
- realloc.
- make_unique.
- make_shared.
- allocate_shared.
- Custom allocators.
- std::pmr.
- Object pools.
- Stack-backed memory resources.

### Move and copy fixtures

Include:

- Trivial copies.
- Non-trivial copies.
- Move-only types.
- Copy-only types.
- User-defined move constructors.
- Move constructors that allocate.
- Const-qualified move arguments.
- Rvalue reference binding.
- Perfect forwarding.
- Copy and move assignment.
- Implicit moves.
- Multiple overloads.
- Deleted constructors.
- Explicit and implicit conversions.

### Elision fixtures

Include:

- Direct prvalue construction.
- NRVO candidates.
- Non-NRVO return paths.
- Explicit std::move returns.
- Multiple possible return objects.
- Language-standard-dependent behavior.

### Container fixtures

Include:

- vector construction.
- vector copying.
- vector movement.
- vector reserve.
- vector growth.
- Nested containers.
- String construction.
- Small and large strings.
- std::function.
- Lambda captures.
- Shared ownership.

### Storage and lifetime fixtures

Include:

- Automatic variables.
- Static variables.
- Thread-local variables.
- Dynamic objects.
- Temporaries.
- Reference binding.
- Lifetime extension.
- RAII objects.
- Explicit destruction.
- Coroutines where supported.

### Modules and packages

Include:

- C++23 named modules.
- C++26 named modules.
- Interface partitions.
- Internal partitions.
- Separate implementation units.
- Cross-target module dependencies.
- import std.
- Mixed headers and named modules.
- External module packages.
- Conditional compilation.
- Shared translation units.
- Configuration-specific behavior.

Use actual Xmake compilation contexts.

Preserve traditional C and C++ compatibility.

---

## 49. False-positive and negative tests

Accuracy is central to this feature.

Add explicit negative tests verifying that the IDE does not incorrectly classify:

- std::move as an actual move in every context.
- Rvalue-reference binding as ownership transfer.
- Placement new as an ordinary heap allocation.
- Every local variable as physically stack-allocated.
- Every std::string construction as an allocation.
- Every vector.push_back as a reallocation.
- Every lambda as a heap allocation.
- Every move constructor as allocation-free.
- Every copy as expensive.
- Every prvalue as a materialized temporary.
- Every NRVO candidate as confirmed optimized.
- Every use of a moved-from object as undefined behavior.
- Every virtual call as an indirect runtime branch.
- Every allocator request as fresh operating-system heap memory.
- Unavailable function implementations as allocation-free.
- Uninstantiated template behavior as a confirmed runtime operation.

Measure precision on representative fixtures.

Document known false positives and false negatives.

Do not optimize for the number of highlighted expressions.

Optimize for correctness and usefulness.

---

## 50. Real native integration tests

Validate complete user-facing workflows.

At minimum:

1. Open a trusted Xmake workspace.
2. Open a native source file.
3. Enable Performance Insights.
4. Verify explicit allocation highlighting.
5. Verify hidden allocation highlighting.
6. Verify conditional allocation highlighting.
7. Verify placement-new classification.
8. Verify copy-construction highlighting.
9. Verify move-construction highlighting.
10. Verify ineffective-move highlighting.
11. Verify reference binding without movement.
12. Verify automatic-storage information.
13. Verify object versus resource-storage distinction.
14. Verify direct-construction information.
15. Verify NRVO eligibility information.
16. Verify temporary-object highlighting.
17. Open a semantic explanation tooltip.
18. Navigate to the underlying declaration.
19. Toggle inspection categories.
20. Switch presentation modes.
21. Open Performance Explorer.
22. Filter allocation and move findings.
23. Navigate from a finding to source.
24. Inspect findings associated with a named module.
25. Switch compilation contexts.
26. Verify context-specific findings.
27. Modify an editor buffer.
28. Verify document-version correctness.
29. Switch workspaces.
30. Verify stale findings are rejected.
31. Revoke trust.
32. Verify analysis cancellation.
33. Verify actual MCP inspection.

Test C++23 and C++26 on the reference profile.

Test representative traditional C++ projects.

Test unsupported or missing-analyzer states.

A skipped test must not be reported as verified functionality.

---

## 51. Performance measurements

Measure actual analysis overhead.

Use representative fixtures containing:

- Small source files.
- Large source files.
- Template-heavy code.
- STL-heavy code.
- Module interfaces.
- Multiple partitions.
- Multi-target workspaces.
- Large module-based applications.

Record:

- Analyzer startup time.
- Initial analysis duration.
- Time to first editor findings.
- Time to update findings after edits.
- AST reuse effectiveness.
- Analysis cache behavior.
- Context-switch duration.
- Workspace-wide analysis duration.
- Memory consumption.
- CPU usage.
- Editor responsiveness.
- Cancellation latency.

Compare against the baseline without Performance Insights enabled.

Separate LLVM analysis cost from Pitstop UI overhead.

Do not invent performance targets or measurements.

Investigate and document expensive inspection categories.

Provide a responsive fallback when full analysis is unavailable.

---

## 52. Visual verification

Capture and inspect real light and dark screenshots.

Include:

- Explicit heap-allocation highlighting.
- Hidden allocation highlighting.
- Conditional allocation highlighting.
- Copy highlighting.
- Move highlighting.
- Ineffective move.
- Copy elision.
- Automatic storage.
- Combined allocation and copy findings.
- Performance tooltip.
- Optional inline hints.
- Performance Insights settings.
- On-demand overlay.
- Performance Explorer.
- Module-aware performance findings.
- Traditional header-based project.
- C++26 named-module project.
- Stale analysis state.
- Missing-analyzer state.

Use actual analyzed fixture code.

Do not fabricate semantic findings.

### Visual direction

The result should feel inspired by professional JetBrains IDEs while preserving Pitstop's identity.

Prefer:

- Subtle decorations.
- Compact typography.
- Clear explanations.
- Restrained color.
- Existing theme tokens.
- Consistent spacing.
- Existing tool-window conventions.
- Progressive disclosure.

Avoid:

- Excessive inline labels.
- Large decorative cards inside the editor.
- Overly saturated highlighting.
- Multiple competing underlines.
- Treating normal operations as errors.
- Unrelated UI redesign.

Evaluate a realistic file containing many findings, not only isolated demonstration snippets.

The editor must remain comfortable for everyday development.

---

## 53. Preserve existing functionality

Rerun applicable regression coverage for:

- Native project creation.
- Declarative templates.
- Native project editing.
- Xmake workspace evaluation.
- clangd.
- Traditional C and C++ language intelligence.
- Advanced Module Intelligence.
- Module API Explorer.
- Module autoimport.
- Module refactoring.
- Compilation-context selection.
- Xrepo package management.
- Package-module integration.
- Native Build and Run.
- Native Debugging.
- Advanced Native Debugging.
- Memory Viewer.
- Registers.
- Disassembly.
- Terminal.
- Git.
- LSP.
- DAP.
- MCP.
- Workspace trust.
- Process ownership.
- Editor rendering.
- Theme handling.
- Inlay hints.
- Diagnostics.

Preserve all general-purpose capabilities protected during Phase 7.5.

Do not remove:

- Discord Rich Presence.
- HTTP Client.
- OpenAPI.
- Docker and Docker Compose.
- Container Explorer.
- OpenTelemetry.
- BDD and Gherkin.
- Auxiliary language services.
- File previews.
- Generic update infrastructure.

Do not reintroduce obsolete managed-development backends.

Run locked restore.

Run the complete solution build.

Run applicable unit, headless integration and real native test suites.

Report passed, failed, skipped and timed-out tests separately.

---

## 54. Packaging verification

Build clean native distributions using the established packaging infrastructure.

Verify:

- Application startup.
- Analyzer discovery.
- Performance Insights configuration.
- Actual native semantic analysis.
- Editor annotations.
- Performance Explorer.
- Module integration.
- Analyzer cancellation.
- Application shutdown.
- Process cleanup.
- State isolation.

If a native analysis helper is introduced or extended, review:

- Licensing.
- Third-party notices.
- LLVM version compatibility.
- Runtime dependencies.
- Architecture.
- Distribution size.
- Discovery.
- Failure handling.
- Update compatibility.

Do not accidentally bundle a complete LLVM SDK.

Do not include temporary AST caches or analysis artifacts in distributions.

Verify Windows portable packaging.

Verify installer packaging, distinguishing package creation from actual installation.

Do not claim Linux or macOS verification without performing it.

---

## 55. Documentation

Create or update:

`docs/architecture/cpp-performance-insights.md`

Document:

- Actual analysis architecture.
- Phase 11 semantic infrastructure reuse.
- Clang capabilities.
- Analyzer implementation.
- Supported toolchains.
- Finding model.
- Evidence classifications.
- Explicit allocation analysis.
- Hidden allocation analysis.
- Custom allocators.
- Container reallocation.
- Storage duration.
- Copy semantics.
- Move semantics.
- Ineffective moves.
- Copy elision.
- NRVO.
- Temporary objects.
- Implicit conversions.
- Ownership.
- Smart pointers.
- Lifetime.
- Coroutine findings.
- Library effect models.
- Custom model authoring.
- Editor decorations.
- Tooltips.
- Inline hints.
- Performance Explorer.
- Module integration.
- Package integration.
- Compilation-context handling.
- Unsaved-buffer handling.
- Incremental analysis.
- MCP.
- Security.
- Performance measurements.
- Test results.
- Packaging.
- Known limitations.
- Future runtime profiling integration.

Update:

- README.md.
- AGENTS.md.
- CLAUDE.md.
- User documentation.
- Native toolchain documentation.
- Existing semantic architecture documents.
- Roadmap.

Provide practical tutorials covering:

1. Finding hidden allocations.
2. Understanding actual move and copy operations.
3. Understanding object storage versus dynamically managed resources.
4. Inspecting temporary objects.
5. Understanding NRVO.
6. Configuring Performance Insights.
7. Inspecting a module's performance-related findings.
8. Adding a local library effect model where supported.

Clearly distinguish semantic facts, possible effects, optimization opportunities and runtime measurements.

---

## 56. Recommended implementation sequence

### Phase 11.5A — Semantic capability validation

- Inspect Phase 11.
- Audit existing semantic infrastructure.
- Probe Clang AST capabilities.
- Probe available clang-tidy inspections.
- Establish the finding and evidence model.
- Create reproducible semantic fixtures.

### Phase 11.5B — Copy, move and storage semantics

- Implement actual constructor classification.
- Implement assignment classification.
- Implement reference-binding distinctions.
- Implement ineffective-move inspections.
- Implement storage-duration classification.
- Implement direct construction and NRVO information.
- Validate actual compiler-selected operations.

### Phase 11.5C — Allocation intelligence

- Implement explicit allocation detection.
- Implement placement-new distinction.
- Implement hidden allocation models.
- Implement container-growth models.
- Implement allocator-aware effects.
- Implement temporary-object analysis.
- Validate negative cases.

### Phase 11.5D — Editor experience

- Implement semantic decorations.
- Implement subtle underlines.
- Implement explanatory tooltips.
- Implement optional inlay hints.
- Implement configurable inspection categories.
- Implement on-demand presentation.
- Verify light and dark themes.

### Phase 11.5E — Advanced effects

- Investigate interprocedural allocation propagation.
- Improve ownership inspection.
- Investigate lifetime effects.
- Investigate lambda and type-erasure costs.
- Investigate coroutine allocation.
- Add safe performance quick fixes.

### Phase 11.5F — Performance Explorer and modules

- Implement searchable findings.
- Implement target and module grouping.
- Integrate confirmed package contexts.
- Integrate Module API Explorer.
- Implement custom library models where justified.

### Phase 11.5G — Lifecycle and performance

- Optimize AST reuse.
- Implement reliable invalidation.
- Preserve document versions.
- Improve cancellation.
- Measure actual analysis overhead.
- Verify editor responsiveness.

### Phase 11.5H — MCP and stabilization

- Integrate performance inspection operations into MCP.
- Run deterministic tests.
- Run real native integration tests.
- Run regression suites.
- Capture and inspect screenshots.
- Validate packaging.
- Document capabilities and limitations.
- Establish readiness for Phase 12.

Complete each subphase using coherent, reviewable commits.

Keep the solution buildable throughout.

Do not accumulate one enormous unreviewable diff.

---

## 57. Constraints and non-goals

- Pitstop remains implemented in C#, .NET and Avalonia.
- C++ Performance Insights is a first-class integrated IDE capability.
- Do not depend on the future Plugin SDK.
- Use actual Clang semantic evidence.
- Reuse Phase 11 semantic infrastructure.
- Reuse existing editor-decoration infrastructure.
- Reuse existing native project-system contracts.
- No custom general-purpose C++ parser.
- No replacement for clangd.
- No replacement for Xmake.
- No independent production BMI scheduler.
- No LLVM modifications without a separate approved decision.
- No mandatory proprietary dependencies.
- No uncontrolled project-provided analyzer extensions.
- No arbitrary template or inspection scripting.
- No fabricated allocation counts.
- No fabricated physical memory placement.
- No fabricated copy or move semantics.
- No fabricated optimization results.
- No universal assumptions about STL implementations.
- No hard-coded standard-library memory layouts.
- No automatic ownership-changing refactorings.
- No speculative ABI guarantees.
- No runtime heap profiler yet.
- No runtime allocation instrumentation yet.
- No automatic sanitizer integration.
- No automatic compiler-flag changes.
- No automatic toolchain downloads.
- No CMake provider implementation yet.
- No unrelated debugger development.
- No unrelated package-manager development.
- No unrelated IDE redesign.
- Do not regress native project creation.
- Do not regress Xmake.
- Do not regress clangd.
- Do not regress Advanced Module Intelligence.
- Do not regress module autoimport or refactoring.
- Do not regress Xrepo package management.
- Do not regress native debugging.
- Do not remove protected general-purpose IDE functionality.
- Do not overwrite user-owned compilation databases.
- Do not overwrite Xmake-managed BMIs.
- Do not silently write unsaved buffers to disk.
- Do not discard existing user changes.
- Do not weaken workspace trust.
- Do not weaken process ownership.
- Keep the IDE responsive.
- Keep editor presentation restrained.
- Preserve licensing and attribution.
- Do not publish releases or tags without explicit approval.

---

## 58. Acceptance criteria

### Semantic correctness

1. Actual copy constructors are identified.
2. Actual move constructors are identified.
3. Copy and move assignment are distinguished.
4. std::move is not automatically classified as an actual move.
5. Reference binding is distinguished from object construction.
6. Ineffective moves are identified where verified.
7. Direct construction is distinguished from optional copy elision.
8. NRVO eligibility is distinguished from actual optimization.
9. Temporary objects are identified without inventing materialization.
10. Findings correspond to the active compilation context.

### Allocation intelligence

11. Explicit dynamic allocation expressions are highlighted.
12. Verified hidden allocation operations are highlighted.
13. Conditional allocation behavior is represented accurately.
14. Placement construction is distinguished from ordinary allocation.
15. Custom allocator behavior is not falsely represented as ordinary heap allocation.
16. Potential container reallocations are identified.
17. Container growth is not presented as unconditional allocation.
18. Standard-library implementation uncertainty is preserved.

### Storage and ownership

19. Automatic storage duration is identified.
20. Static storage duration is identified.
21. Thread storage duration is identified.
22. Dynamic storage duration is identified.
23. Object storage is distinguished from owned resource storage.
24. Automatic storage is not incorrectly equated with confirmed physical stack placement.
25. Verified ownership transfers are identified.
26. Shared ownership operations are accurately represented.

### Editor experience

27. Performance findings appear through subtle editor decorations.
28. Semantic explanation tooltips are available.
29. Optional inline hints are available.
30. Inspection categories are configurable.
31. Noisy trivial findings are disabled by default.
32. Overlapping findings remain readable.
33. Existing editor diagnostics and debugger decorations remain functional.
34. Light and dark themes remain coherent.
35. Performance Explorer supports searching and filtering actual findings.

### Native integration

36. Performance Insights works with validated C++23 projects.
37. Performance Insights works with validated C++26 projects.
38. Named-module interfaces are supported.
39. Module partitions are supported.
40. Traditional header-based projects remain supported.
41. Confirmed module ownership is integrated.
42. Package contexts are preserved where available.
43. Compilation-context switching updates findings correctly.

### Lifecycle and security

44. Findings are associated with valid document versions.
45. Obsolete findings cannot update newer editor state.
46. Unsaved user buffers remain intact.
47. Analysis does not trigger ordinary project builds on keystrokes.
48. Analyzer operations are cancelable.
49. Workspace trust remains enforced.
50. Analyzer failures do not crash the IDE.
51. MCP uses the same analysis state as the UI.

### Verification

52. Deterministic unit tests pass.
53. Real native semantic fixtures validate implemented behavior.
54. Negative tests demonstrate protection against common false classifications.
55. Existing native functionality remains operational.
56. Protected general-purpose IDE capabilities remain intact.
57. Locked restore passes.
58. The complete solution builds successfully.
59. Actual performance measurements are recorded.
60. Real light and dark screenshots are inspected.
61. Windows packaging is verified.
62. Documentation accurately describes implemented behavior.
63. Optional and unsupported analysis capabilities are explicitly documented.

Do not silently downgrade mandatory core capabilities.

If reliable semantic classification is blocked by an unavailable LLVM interface, identify the concrete blocker before declaring the corresponding capability complete.

Do not replace semantic analysis with keyword-based highlighting.

---

## 59. Final deliverables

Provide:

- C++ Performance Insights architecture.
- Reusable semantic analysis integration.
- Compiler-confirmed copy and move classification.
- Explicit dynamic allocation inspection.
- Hidden allocation inspection.
- Potential allocation and reallocation inspection.
- Storage-duration inspection.
- Placement-construction distinction.
- Temporary-object inspection.
- Copy elision and NRVO inspection.
- Ineffective-move inspection.
- Verified ownership-related findings.
- Versioned library effect catalog.
- Custom library models where supported.
- Subtle editor decorations.
- Explanatory tooltips.
- Optional inlay hints.
- Configurable inspection settings.
- On-demand performance overlay.
- Performance Explorer.
- Module-aware performance findings.
- Package-aware analysis context.
- Safe performance quick fixes where verified.
- MCP integration.
- Deterministic unit tests.
- Real native fixtures.
- False-positive and negative tests.
- Real integration tests.
- Performance measurements.
- Light and dark screenshots.
- Packaging verification.
- Architecture documentation.
- User-facing documentation.
- Explicit supported-capability and limitation matrix.
- Future native profiling integration plan.

The final implementation report must distinguish:

- Compiler-confirmed semantic facts.
- Library-defined effects.
- Conditional runtime behavior.
- Potential effects.
- Optimization opportunities.
- Generated-code observations where available.
- Unsupported analysis.
- Unverified behavior.
- False positives.
- False negatives.
- Platform restrictions.
- Toolchain restrictions.
- Performance overhead.
- Test results.
- Deferred functionality.

Do not begin Phase 12 until the Phase 11.5 acceptance criteria have been evaluated.

---

## 60. Final principle

Pitstop should make the hidden behavior of modern C++ visible.

A developer should be able to look at an expression and understand:

- Whether an object is copied.
- Whether an object is moved.
- Whether a reference is merely bound.
- Whether a temporary is materialized.
- Whether a dynamic allocation is requested.
- Whether an allocation may occur indirectly.
- Whether container storage may grow.
- Whether ownership changes.
- What storage duration applies.
- Whether direct construction or copy elision is possible.
- Which conclusions are certain and which remain conditional.

Do not confuse static analysis with runtime measurement.

Do not confuse semantic movement with std::move syntax.

Do not confuse automatic storage with confirmed physical stack placement.

Do not confuse an allocator request with a guaranteed fresh heap allocation.

Make the implicit explicit.

Make the potentially expensive understandable.

Make modern C++ performance awareness a natural part of everyday editing.

Preserve the beauty and readability of the editor.

**Pitstop — The modules-first C++ IDE.**
