using Hotline.Core.Chat;

namespace Hotline.Core.Tests.Chat;

public sealed class AnswerRulesTests
{
    [Theory]
    [InlineData("a1", true)]
    [InlineData("st-1", false)]
    [InlineData("demo-2", false)]
    [InlineData("ST-1", true)] // ordinal: only Hotline's own prefixes
    public void Self_test_and_demo_answers_are_not_real(string id, bool real) => Assert.Equal(real, AnswerRules.IsReal(id));

    [Fact]
    public void Copy_takes_the_latest_finished_nonempty_answer_that_was_not_replaced()
    {
        Assert.Equal("two", AnswerRules.LastCopyable([(false, true, "one"), (false, true, "two"), (false, false, "writing"), (true, true, "retried"), (false, true, "")]));
        Assert.Null(AnswerRules.LastCopyable([(false, false, "writing"), (true, true, "old")]));
        Assert.Null(AnswerRules.LastCopyable([]));
    }
}
