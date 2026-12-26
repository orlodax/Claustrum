using Claustrum.Metaconcert;

namespace Claustrum.Tests.Metaconcert.Reasoning;

public sealed class CheckableClaimsTests
{
    // "There was nothing to check" is said only when every claim says so itself.
    [Theory]
    [InlineData("K1. \"No permit\" (para 2) [public]", "K1", "")]
    [InlineData("K1. a [U3] [author-only]\nK2. b\n  [repo]", "", "K2")]
    [InlineData("K1. a [public, author-only]", "K1", "")]
    [InlineData("**K1.** a [repo] or [public]", "K1", "K1")]
    [InlineData("K1. a [pubblico]\nK2. b [solo l'autore]", "K1", "")]
    [InlineData("K1. a, checked anywhere", "K1", "")]
    [InlineData("K1. a [author-only]", "", "")]
    [InlineData("- a claim nobody numbered [public]", "?", "")]
    [InlineData("none", "", "")]
    [InlineData("-", "", "")]
    public void TheTagsSayWhereAClaimCanBeChecked(string claims, string publicly, string repository)
    {
        CheckableClaims read = CheckableClaims.Read(claims);

        Assert.Equal((publicly, repository), (string.Join(',', read.Public.Select(id => id.Length == 0 ? "?" : id)), string.Join(',', read.Repository)));
    }

    [Theory]
    [InlineData("K1, K3", false, true)]
    [InlineData("K2: only the author knows", true, false)]
    [InlineData("K3", false, false)]
    [InlineData("K3", true, true)]
    [InlineData("every page refused to open", false, true)]
    [InlineData("none", false, false)]
    [InlineData("Nessuna.", false, false)]
    public void WhatOnlyTheAuthorKnowsIsNoGap(string notChecked, bool repositoryNamed, bool expected) =>
        Assert.Equal(expected, new CheckableClaims(["K1"], ["K3"]).AnyIn(notChecked, repositoryNamed));
}
