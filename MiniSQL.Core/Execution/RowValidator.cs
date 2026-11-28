using MiniSQL.Core.Common;
using MiniSQL.Core.Exceptions;
using MiniSQL.Core.Storage;

namespace MiniSQL.Core.Execution;

/// <summary>
/// Перевіряє готовий рядок проти схеми ДО запису на диск: типи, NOT NULL, розмір рядків і всього кортежу.
/// Це дає виконавцям INSERT/UPDATE змогу перевірити всі рядки першими й нічого не змінити при помилці.
/// </summary>
internal static class RowValidator
{
    public static Tuple Build(DataValue[] values, Schema schema)
    {
        var tuple = new Tuple(values);

        // Кидає ExecutionException для NULL у NOT NULL, невідповідності типів, надто довгого рядка
        int size = TupleSerializer.CalculateSerializedSize(tuple, schema);
        if (size > SlottedPage.MaxTupleSize)
        {
            throw new ExecutionException(
                $"Row is too large ({size} bytes); maximum supported row size is {SlottedPage.MaxTupleSize} bytes.");
        }

        return tuple;
    }
}
