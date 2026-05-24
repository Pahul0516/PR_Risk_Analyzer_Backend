using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DemoApp.Services;

public class OrderService
{
    private readonly IOrderRepository _orderRepository;
    private readonly IPaymentProcessor _paymentProcessor;
    private readonly IInventoryService _inventoryService;

    public OrderService(
        IOrderRepository orderRepository,
        IPaymentProcessor paymentProcessor,
        IInventoryService inventoryService)
    {
        _orderRepository = orderRepository;
        _paymentProcessor = paymentProcessor;
        _inventoryService = inventoryService;
    }

    public async Task<Order> CreateOrderAsync(CreateOrderRequest request)
    {
        // Validate stock levels before creating order
        foreach (var item in request.Items)
        {
            var available = await _inventoryService.GetStockAsync(item.ProductId);
            if (available < item.Quantity)
                throw new InsufficientStockException(item.ProductId, item.Quantity, available);
        }

        var order = new Order
        {
            Id = Guid.NewGuid(),
            CustomerId = request.CustomerId,
            Items = request.Items,
            Status = OrderStatus.Pending,
            CreatedAt = DateTime.UtcNow,
            Total = CalculateTotal(request.Items)
        };

        await _orderRepository.SaveAsync(order);
        await _inventoryService.ReserveStockAsync(order);

        return order;
    }

    public async Task<PaymentResult> ProcessPaymentAsync(Guid orderId, PaymentDetails payment)
    {
        var order = await _orderRepository.GetByIdAsync(orderId)
            ?? throw new OrderNotFoundException(orderId);

        if (order.Status != OrderStatus.Pending)
            throw new InvalidOrderStateException(orderId, order.Status);

        var result = await _paymentProcessor.ChargeAsync(order.Total, payment);

        order.Status = result.Success ? OrderStatus.Paid : OrderStatus.PaymentFailed;
        order.PaymentReference = result.TransactionId;
        await _orderRepository.UpdateAsync(order);

        return result;
    }

    public async Task CancelOrderAsync(Guid orderId, string reason)
    {
        var order = await _orderRepository.GetByIdAsync(orderId)
            ?? throw new OrderNotFoundException(orderId);

        if (order.Status == OrderStatus.Shipped || order.Status == OrderStatus.Delivered)
            throw new InvalidOperationException("Cannot cancel an order that has already shipped.");

        if (order.Status == OrderStatus.Paid)
            await _paymentProcessor.RefundAsync(order.PaymentReference!);

        await _inventoryService.ReleaseStockAsync(order);

        order.Status = OrderStatus.Cancelled;
        order.CancellationReason = reason;
        order.CancelledAt = DateTime.UtcNow;
        await _orderRepository.UpdateAsync(order);
    }

    public async Task<IReadOnlyList<Order>> GetOrderHistoryAsync(Guid customerId, int pageSize = 20)
    {
        return await _orderRepository.GetByCustomerAsync(customerId, pageSize);
    }

    private static decimal CalculateTotal(IEnumerable<OrderItem> items)
    {
        decimal total = 0;
        foreach (var item in items)
            total += item.UnitPrice * item.Quantity;
        return total;
    }
}
